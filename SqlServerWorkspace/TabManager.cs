using AvalonDock.Layout;

using Microsoft.Web.WebView2.Wpf;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Views.Controls;

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 에디터 탭 하나의 상태. WebView2.Tag에 둔다.
	/// Manager는 탭을 연 DB로 고정된 사본이라, 트리에서 다른 DB를 눌러도 이 탭의 저장/실행 대상은 바뀌지 않는다.
	/// </summary>
	public sealed class EditorTabContext
	{
		public required string Key { get; init; }
		public required SqlManager Manager { get; init; }
		public required TreeNodeType Type { get; init; }

		/// <summary>
		/// 개체 표시 이름. 쿼리 탭은 빈 문자열.
		/// </summary>
		public required string ObjectName { get; init; }
		public required string Title { get; init; }

		/// <summary>
		/// F6 참조 분석 결과를 붙일 트리 노드 경로.
		/// </summary>
		public string NodePath { get; init; } = string.Empty;

		public WebView2? WebView { get; set; }
		public bool IsRunning => running != null;
		public bool IsClosed => closed.IsCancellationRequested;

		private readonly TaskCompletionSource<bool> loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly CancellationTokenSource closed = new();
		private CancellationTokenSource? running;

		/// <summary>
		/// 실행(F5)/저장(Ctrl+S)을 시작한다. 이미 실행 중이면 null. 돌려준 토큰은 Ctrl+Break나 탭 닫기로 취소된다.
		/// 편집기 텍스트를 읽는(await) 동안 키를 한 번 더 누르면 같은 쿼리가 두 번 실행되지 않게, 읽기 전에 부른다.
		/// </summary>
		internal CancellationToken? TryBeginRun()
		{
			if (running != null)
			{
				return null;
			}

			running = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
			return running.Token;
		}

		internal void EndRun()
		{
			running?.Dispose();
			running = null;
		}

		/// <summary>
		/// 진행 중인 실행을 취소한다. 실행 중이 아니면 false.
		/// </summary>
		public bool CancelRun()
		{
			if (running == null)
			{
				return false;
			}

			running.Cancel();
			return true;
		}

		/// <summary>
		/// 에디터에 내용이 채워지면 완료된다(성공 여부).
		/// </summary>
		public Task<bool> Loaded => loaded.Task;

		/// <summary>
		/// 탭이 닫히면 취소된다. 초기화 중에 닫으면 WebView2가 정리되면서 기다리던 작업이 끝나지 않으므로 이것으로 빠져나온다.
		/// </summary>
		public CancellationToken ClosedToken => closed.Token;

		internal void SetLoaded(bool success) => loaded.TrySetResult(success);

		/// <summary>
		/// 탭이 닫힐 때 부른다. 진행 중인 초기화를 끝내고, 이후 오류는 로그에 남기지 않는다.
		/// </summary>
		public void MarkClosed()
		{
			closed.Cancel();
			SetLoaded(false);
		}
	}

	public static partial class TabManager
	{
		static readonly string _userDataFolder = ResolveUserDataFolder();
		static Mutex? _primaryInstanceMutex;
		static int _queryCounter;

		public static string UserDataFolder => _userDataFolder;

		/// <summary>
		/// 사용자 데이터 폴더 결정과 남은 폴더 정리를 앱 시작 시점으로 앞당긴다.
		/// 첫 탭을 열 때까지 미루면 그 순간 지연이 생기고, 정리 시점도 예측할 수 없다.
		/// </summary>
		public static void PrepareEnvironment()
		{
			CreateDirectory(_userDataFolder);
		}

		/// <summary>
		/// WebView2는 하나의 사용자 데이터 폴더를 여러 프로세스가 동시에 쓰는 것을 지원하지 않는다.
		/// 그대로 두면 두 번째 인스턴스를 띄우는 순간 먼저 떠 있던 인스턴스의 에디터가 죽는다.
		/// 먼저 뜬 인스턴스만 기본 폴더(캐시 재사용)를 쓰고, 나머지는 PID별 폴더를 쓴다.
		/// </summary>
		private static string ResolveUserDataFolder()
		{
			var rootPath = AppPaths.WebViewRootDirectory;

			CleanUpAbandonedUserDataFolders(rootPath);

			try
			{
				_primaryInstanceMutex = new Mutex(true, @"Local\SqlServerWorkspace.WebView2.Primary", out var isPrimaryInstance);
				if (isPrimaryInstance)
				{
					return CreateDirectory(Path.Combine(rootPath, "default"));
				}
			}
			catch
			{
				// 뮤텍스를 잡지 못하면 그냥 인스턴스 전용 폴더를 쓴다.
			}

			return CreateDirectory(Path.Combine(rootPath, $"instance-{Environment.ProcessId}"));
		}

		private static string CreateDirectory(string path)
		{
			try
			{
				Directory.CreateDirectory(path);
			}
			catch
			{
				// 생성 실패 시에도 경로는 넘긴다. WebView2가 자체적으로 다시 시도한다.
			}

			return path;
		}

		/// <summary>
		/// 비정상 종료 등으로 남은 이전 인스턴스의 폴더를 정리한다.
		/// </summary>
		private static void CleanUpAbandonedUserDataFolders(string rootPath)
		{
			const string prefix = "instance-";

			try
			{
				if (!Directory.Exists(rootPath))
				{
					return;
				}

				var currentProcessName = Process.GetCurrentProcess().ProcessName;

				foreach (var directory in Directory.GetDirectories(rootPath, $"{prefix}*"))
				{
					var suffix = Path.GetFileName(directory)[prefix.Length..];

					if (!int.TryParse(suffix, out var processId) || processId == Environment.ProcessId)
					{
						continue;
					}

					if (IsProcessAlive(processId, currentProcessName))
					{
						continue;
					}

					try
					{
						Directory.Delete(directory, true);
					}
					catch
					{
						// 잠겨 있으면 다음 실행 때 다시 시도한다.
					}
				}
			}
			catch
			{
				// 정리 실패가 앱 시작을 막으면 안 된다.
			}
		}

		private static bool IsProcessAlive(int processId, string processName)
		{
			try
			{
				using var process = Process.GetProcessById(processId);
				return !process.HasExited && process.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase);
			}
			catch (ArgumentException)
			{
				return false; // 이미 종료된 PID
			}
			catch
			{
				return true; // 확인할 수 없으면 살아 있는 것으로 간주해 지우지 않는다.
			}
		}

		public static LayoutDocument? GetCurrentTab(this LayoutDocumentPane layoutDocumentPane)
		{
			ArgumentNullException.ThrowIfNull(layoutDocumentPane);

			if (layoutDocumentPane.SelectedContent is LayoutDocument selectedDocument)
			{
				return selectedDocument;
			}

			return null;
		}

		#region Tab Identity
		/// <summary>
		/// 탭을 구분하는 키(연결/DB/종류/이름). 예전에는 탭 제목(=이름)만 비교해서
		/// 다른 DB나 서버의 같은 이름 개체를 열면 엉뚱한 탭이 선택됐다.
		/// </summary>
		public static string GetTabKey(string connectionId, string database, TreeNodeType type, string name)
		{
			return TreePath.ForObject(connectionId, database, TreeViewManager.GetTitle(type), name);
		}

		/// <summary>
		/// 레이아웃 전체의 문서 탭. 탭을 끌어 창을 나누거나 띄우면 원래 문서 창(EntryDocumentPane) 밖으로 나간다.
		/// 예전에는 그 창의 Children만 봐서, 옮긴 탭을 못 찾아 같은 개체의 탭이 하나 더 열렸고(나중에 저장한 쪽이 이김)
		/// 이름 변경/삭제/연결 삭제 때도 그 탭이 닫히지 않았다.
		/// </summary>
		public static IEnumerable<LayoutDocument> GetAllDocuments(this LayoutDocumentPane layoutDocumentPane)
		{
			if (layoutDocumentPane.Root is LayoutRoot root)
			{
				return root.Descendents().OfType<LayoutDocument>();
			}

			return layoutDocumentPane.Children.OfType<LayoutDocument>();
		}

		public static LayoutDocument? FindTab(this LayoutDocumentPane layoutDocumentPane, string key)
		{
			return layoutDocumentPane.GetAllDocuments().FirstOrDefault(x => string.Equals(x.ContentId, key, StringComparison.OrdinalIgnoreCase));
		}

		public static LayoutDocument? FindObjectTab(this LayoutDocumentPane layoutDocumentPane, string connectionId, string database, TreeNodeType type, string name)
		{
			return layoutDocumentPane.FindTab(GetTabKey(connectionId, database, type, name));
		}

		public static void CloseObjectTab(this LayoutDocumentPane layoutDocumentPane, string connectionId, string database, TreeNodeType type, string name)
		{
			layoutDocumentPane.FindObjectTab(connectionId, database, type, name)?.Close();
		}

		/// <summary>
		/// 이 연결로 연 탭(개체 탭, 쿼리 탭).
		/// </summary>
		public static List<LayoutDocument> GetConnectionTabs(this LayoutDocumentPane layoutDocumentPane, string connectionId)
		{
			var prefix = TreePath.Root(connectionId) + TreePath.Separator;
			return layoutDocumentPane.GetAllDocuments().Where(x => x.ContentId?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true).ToList();
		}

		public static void CloseConnectionTabs(this LayoutDocumentPane layoutDocumentPane, string connectionId)
		{
			foreach (var document in layoutDocumentPane.GetConnectionTabs(connectionId))
			{
				document.Close();
			}
		}

		/// <summary>
		/// 이 연결로 연 탭들이 쓰는 연결 사본. 비밀번호만 바꿨을 때 열린 탭에도 반영한다.
		/// </summary>
		public static IEnumerable<SqlManager> GetConnectionTabManagers(this LayoutDocumentPane layoutDocumentPane, string connectionId)
		{
			foreach (var document in layoutDocumentPane.GetConnectionTabs(connectionId))
			{
				switch (document.Content)
				{
					case WebView2 { Tag: EditorTabContext context }:
						yield return context.Manager;
						break;

					case TableViewControl { Manager: SqlManager manager }:
						yield return manager;
						break;
				}
			}
		}

		/// <summary>
		/// XAML에 들어 있는 빈 자리표시 문서를 첫 탭을 열 때 치운다.
		/// </summary>
		private static void RemovePlaceholderDocuments(LayoutDocumentPane layoutDocumentPane)
		{
			foreach (var placeholder in layoutDocumentPane.Children.OfType<LayoutDocument>().Where(x => x.Content == null && string.IsNullOrEmpty(x.ContentId)).ToList())
			{
				layoutDocumentPane.Children.Remove(placeholder);
			}
		}

		/// <summary>
		/// 같은 제목의 탭이 이미 있으면 DB(필요하면 서버까지)를 붙여 구분한다.
		/// </summary>
		private static string MakeUniqueTitle(LayoutDocumentPane layoutDocumentPane, string title, SqlManager connection, string database)
		{
			var titles = layoutDocumentPane.GetAllDocuments().Select(x => x.Title).ToList();
			bool IsUsed(string candidate) => titles.Any(x => string.Equals(x, candidate, StringComparison.OrdinalIgnoreCase));

			if (!IsUsed(title))
			{
				return title;
			}

			var withDatabase = $"{title} ({database})";
			if (!IsUsed(withDatabase))
			{
				return withDatabase;
			}

			var withServer = $"{title} ({connection.DisplayName}/{database})";
			var candidate = withServer;
			for (int i = 2; IsUsed(candidate); i++)
			{
				candidate = $"{withServer} {i}";
			}
			return candidate;
		}

		private static LayoutDocument CreateDocument(LayoutDocumentPane layoutDocumentPane, string key, string title, SqlManager connection, string database)
		{
			RemovePlaceholderDocuments(layoutDocumentPane);

			var document = new LayoutDocument
			{
				Title = MakeUniqueTitle(layoutDocumentPane, title, connection, database),
				ContentId = key,
				ToolTip = $"{connection.DisplayName} / {database}"
			};
			layoutDocumentPane.Children.Add(document);
			return document;
		}
		#endregion

		#region Open
		/// <summary>
		/// 트리 노드에 맞는 탭을 연다. DB 노드는 새 쿼리 탭을 연다.
		/// </summary>
		public static Task<LayoutDocument?> OpenTabAsync(this LayoutDocumentPane layoutDocumentPane, TreeNode node)
		{
			var connection = ResourceManager.GetSqlManager(node);
			if (connection == null)
			{
				return Task.FromResult<LayoutDocument?>(null);
			}

			var database = node.GetDatabaseName();

			if (node.Type == TreeNodeType.DatabaseNode)
			{
				return layoutDocumentPane.OpenQueryTabAsync(connection, database);
			}

			if (!node.IsObjectNode)
			{
				return Task.FromResult<LayoutDocument?>(null);
			}

			return layoutDocumentPane.OpenObjectTabAsync(connection, database, node.Name, node.Type);
		}

		/// <summary>
		/// 개체 탭을 열거나, 이미 열려 있으면 선택한다. 반환된 문서가 에디터면 Content(WebView2).Tag가 EditorTabContext다.
		/// </summary>
		public static async Task<LayoutDocument?> OpenObjectTabAsync(this LayoutDocumentPane layoutDocumentPane, SqlManager connection, string database, string objectName, TreeNodeType type)
		{
			if (type is not (TreeNodeType.TableNode or TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode))
			{
				return null;
			}

			var key = GetTabKey(connection.Id, database, type, objectName);
			var existing = layoutDocumentPane.FindTab(key);
			if (existing != null)
			{
				existing.IsSelected = true;
				return existing;
			}

			var manager = connection.ForDatabase(database);
			var document = CreateDocument(layoutDocumentPane, key, objectName, connection, database);

			if (type == TreeNodeType.TableNode)
			{
				document.Content = new TableViewControl
				{
					Manager = manager,
					Header = objectName
				};
				document.IsSelected = true;
				return document;
			}

			var context = new EditorTabContext
			{
				Key = key,
				Manager = manager,
				Type = type,
				ObjectName = objectName,
				Title = document.Title,
				NodePath = TreePath.ForObject(connection.Id, database, TreeViewManager.GetTitle(type), objectName)
			};

			await InitializeEditorDocumentAsync(document, context);
			return document;
		}

		/// <summary>
		/// 새 쿼리 탭. SSMS처럼 누를 때마다 새 탭을 연다(예전에는 DB당 하나를 재사용했다).
		/// </summary>
		public static async Task<LayoutDocument?> OpenQueryTabAsync(this LayoutDocumentPane layoutDocumentPane, SqlManager connection, string database)
		{
			var number = Interlocked.Increment(ref _queryCounter);
			var key = TreePath.Combine(TreePath.ForDatabase(connection.Id, database), $"Query#{number}");
			var document = CreateDocument(layoutDocumentPane, key, $"{database} : Query {number}", connection, database);

			var context = new EditorTabContext
			{
				Key = key,
				Manager = connection.ForDatabase(database),
				Type = TreeNodeType.DatabaseNode,
				ObjectName = string.Empty,
				Title = document.Title
			};

			await InitializeEditorDocumentAsync(document, context);
			return document;
		}

		private static async Task InitializeEditorDocumentAsync(LayoutDocument document, EditorTabContext context)
		{
			var webView = new WebView2
			{
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
				Tag = context
			};
			webView.KeyDown += EditorWebView_KeyDown;
			context.WebView = webView;

			document.Content = webView;
			document.IsSelected = true;

			using var activity = Common.BeginActivity($"{context.Title} 열기");
			string? error;
			try
			{
				error = await webView.InitializeEditorAsync(_userDataFolder).WaitAsync(context.ClosedToken);
			}
			catch (OperationCanceledException)
			{
				// 초기화 중에 탭을 닫았다.
				return;
			}

			if (error != null)
			{
				if (!context.IsClosed)
				{
					Common.Log($"{context.Title}: {error}", LogType.Error);
				}
				context.SetLoaded(false);
				return;
			}

			await LoadEditorContentAsync(webView, context);
		}

		/// <summary>
		/// 에디터에 개체 정의문과 자동완성 목록을 넣는다.
		/// DB에서 읽은 CREATE는 머리 부분만 ALTER로 바꿔 그대로 저장(Ctrl+S)할 수 있게 한다.
		/// 예전에는 본문 전체의 'create procedure'(주석, 동적 SQL 문자열 포함)를 바꿔 저장 시 본문이 바뀌었고,
		/// CREATE PROC / CREATE VIEW는 바꾸지 않아 저장하면 "이미 있는 개체" 오류가 났다.
		/// 머리의 이름은 실제 이름으로 맞추고, 만들 때의 ANSI_NULLS/QUOTED_IDENTIFIER 설정도 붙인다(SqlScript.BuildEditorScript).
		/// </summary>
		private static async Task LoadEditorContentAsync(WebView2 webView, EditorTabContext context)
		{
			var success = true;

			try
			{
				if (context.Type is TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode)
				{
					var objectName = SqlObjectName.FromDisplayName(context.ObjectName);
					var module = await Task.Run(() => context.Manager.GetModuleDefinition(objectName));
					if (context.IsClosed)
					{
						return;
					}

					if (module == null || module.Definition.Length == 0)
					{
						Common.Log($"{context.Title}: 정의를 읽지 못했습니다. 없는 개체이거나, 암호화되었거나, 권한이 없습니다.", LogType.Warning);
						await webView.SetEditorText(string.Empty);
					}
					else
					{
						await webView.SetEditorText(SqlScript.BuildEditorScript(module.Definition, objectName, module.UsesAnsiNulls, module.UsesQuotedIdentifier));
					}
				}
			}
			catch (Exception ex)
			{
				success = false;
				if (!context.IsClosed)
				{
					Common.Log($"{context.Title}: {ex.Message}", LogType.Error);
				}
			}

			try
			{
				// 탭을 열 때마다 세 번씩 조회하던 것을 캐시에서 가져온다.
				var objectNames = await Task.Run(() => Cache.GetObjectNames(context.Manager));
				if (!context.IsClosed)
				{
					await webView.SetAutocompleteData(objectNames);
				}
			}
			catch (Exception ex)
			{
				// 자동완성 실패는 편집을 막을 이유가 아니다.
				Debug.WriteLine($"자동완성 목록 조회 실패: {ex.Message}");
			}

			if (!context.IsClosed && success)
			{
				Common.Log(context.Title, LogType.Info);
			}

			context.SetLoaded(success);
		}

		#endregion

		#region Editor Commands
		/// <summary>
		/// 에디터 탭 공용 단축키. WebView2는 Ctrl/Alt 조합과 F 키만 KeyDown으로 올려 준다.
		/// </summary>
		private static async void EditorWebView_KeyDown(object sender, KeyEventArgs e)
		{
			if (sender is not WebView2 { Tag: EditorTabContext context } webView)
			{
				return;
			}

			try
			{
				if (IsCancelKey(e.Key, e.SystemKey, Keyboard.Modifiers))
				{
					e.Handled = true;
					if (context.CancelRun())
					{
						Common.Log($"{context.Title}: 실행 취소를 요청했습니다.", LogType.Warning);
					}
					return;
				}

				var isControlDown = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

				switch (e.Key)
				{
					case Key.S when isControlDown:
						e.Handled = true;
						await SaveEditorAsync(webView, context);
						break;

					case Key.F5:
						e.Handled = true;
						await RunEditorQueryAsync(webView, context);
						break;

					case Key.F6:
						// 문서(WORKLOG/CLAUDE.md)에는 있었지만 실제로는 연결되어 있지 않았다.
						e.Handled = true;
						await AnalyzeEditorReferencesAsync(webView, context);
						break;

					default:
						break;
				}
			}
			catch (Exception ex)
			{
				Common.Log($"{context.Title}: {ex.Message}", LogType.Error);
			}
		}

		/// <summary>
		/// 실행 취소 키(SSMS와 같은 Alt+Break, 그리고 Ctrl+Break). Ctrl+Break는 Windows가 Cancel 키로 바꿔 보낸다.
		/// </summary>
		public static bool IsCancelKey(Key key, Key systemKey, ModifierKeys modifiers)
		{
			if (key == Key.Cancel)
			{
				return true;
			}

			var isAltDown = (modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
			return isAltDown && (key == Key.Pause || (key == Key.System && systemKey is Key.Pause or Key.Cancel));
		}

		/// <summary>
		/// Ctrl+S. 뷰/함수/프로시저 탭의 정의를 서버에 반영한다.
		/// 객체를 열 때 CREATE를 ALTER로 바꿔 두므로, 그대로 실행하면 곧 수정이 된다. GO로 나눈 배치도 실행한다.
		/// 쿼리 탭에서는 아무것도 실행하지 않는다. 예전에는 모든 탭에서 편집기 전체를 실행해서,
		/// F5로 일부만 실행하던 쿼리 탭에서 습관처럼 Ctrl+S를 누르면 적어 두기만 한 DELETE까지 실행됐다.
		/// 정의의 머리가 다른 개체를 가리키면(이름을 고쳐 쓴 경우 등) 저장하지 않고,
		/// 정의가 아닌 배치(GO 뒤에 적어 둔 테스트용 EXEC 등)는 실행하지 않는다(SqlScript.PrepareObjectSaveScript).
		/// </summary>
		public static async Task<bool> SaveEditorAsync(WebView2 webView, EditorTabContext context)
		{
			var keyword = SqlManager.GetObjectKeyword(context.Type);
			if (context.Type is not (TreeNodeType.ViewNode or TreeNodeType.FunctionNode or TreeNodeType.ProcedureNode))
			{
				Common.Log($"{context.Title}: 쿼리 탭에는 저장(Ctrl+S)할 개체가 없습니다. 실행은 F5입니다.", LogType.Warning);
				return false;
			}

			if (context.TryBeginRun() is not CancellationToken cancellationToken)
			{
				Common.Log($"{context.Title}: 실행 중입니다. 끝난 뒤 다시 저장하세요.", LogType.Warning);
				return false;
			}

			using var activity = Common.BeginActivity($"{context.Title} 저장", isCancellable: true);
			try
			{
				var text = await webView.GetEditorText();
				if (string.IsNullOrWhiteSpace(text))
				{
					return false;
				}

				var script = SqlScript.PrepareObjectSaveScript(SqlScript.NormalizeNewLines(text), keyword, SqlObjectName.FromDisplayName(context.ObjectName));
				if (script.Problem != null)
				{
					Common.Log($"저장하지 않았습니다 - {context.Title}{Environment.NewLine}{script.Problem}", LogType.Warning);
					return false;
				}

				var result = await Task.Run(() => context.Manager.ExecuteBatches(script.Batches, cancellationToken));
				if (!string.IsNullOrEmpty(result))
				{
					Common.Log($"저장 실패 - {context.Title}{Environment.NewLine}{result}", LogType.Error);
					return false;
				}

				Common.Log($"저장 완료 - {context.Title}", LogType.Success);
				if (script.SkippedBatches.Count > 0)
				{
					Common.Log($"{context.Title}: 정의가 아닌 배치({string.Join(", ", script.SkippedBatches)}번째)는 저장할 때 실행하지 않았습니다. 실행하려면 F5를 쓰세요.", LogType.Warning);
				}
				return true;
			}
			finally
			{
				context.EndRun();
			}
		}

		/// <summary>
		/// 선택 영역(없으면 전체)을 실행해 하단 패널에 결과를 보여준다.
		/// 예전에는 'exec'로 시작하면 따로 파라미터를 잘라 실행했는데, 기본값이 있는 파라미터를 생략하거나
		/// 이름 붙은 파라미터(@a=1)를 쓰면 실패했다. 이제 모든 텍스트를 배치로 그대로 실행한다.
		/// 조회는 백그라운드에서 돌아 UI가 멈추지 않는다. 시간 제한은 없고 Alt+Break/Ctrl+Break나 탭 닫기로 취소한다.
		/// </summary>
		public static async Task<MultipleQueryResult?> RunEditorQueryAsync(WebView2 webView, EditorTabContext context)
		{
			if (context.TryBeginRun() is not CancellationToken cancellationToken)
			{
				Common.Log($"{context.Title}: 이미 실행 중입니다. 취소하려면 Alt+Break(또는 Ctrl+Break)를 누르세요.", LogType.Warning);
				return null;
			}

			using var activity = Common.BeginActivity($"{context.Title} 실행", isCancellable: true);
			try
			{
				var selectedText = await webView.GetSelectedText();
				var text = string.IsNullOrWhiteSpace(selectedText) ? await webView.GetEditorText() : selectedText;
				if (string.IsNullOrWhiteSpace(text))
				{
					return null;
				}

				var normalized = SqlScript.NormalizeNewLines(text);
				var result = await Task.Run(() => context.Manager.ExecuteMultipleQueries(normalized, cancellationToken));
				if (context.IsClosed)
				{
					return result;
				}

				if (Common.MainWindow is MainWindow mainWindow)
				{
					// 오류가 나도 그 전까지 나온 결과와 메시지는 보여준다.
					ResultPanelManager.ShowResults(mainWindow.ResultPane, result);
				}

				if (result.IsCancelled)
				{
					Common.Log($"{context.Title}: {result.ErrorMessage}", LogType.Warning);
				}
				else if (result.HasError)
				{
					Common.Log(result.ErrorMessage, LogType.Error);
				}
				else if (!result.HasTables && !result.HasMessages)
				{
					Common.Log(result.RecordsAffected > 0 ? $"Run Complete ({result.RecordsAffected:N0} rows affected)" : "Run Complete (no results)", LogType.Success);
				}

				if (result.TransactionWarning.Length > 0)
				{
					Common.Log($"{context.Title}: {result.TransactionWarning}", LogType.Warning);
				}

				return result;
			}
			finally
			{
				context.EndRun();
			}
		}

		/// <summary>
		/// F6. 편집 중인(저장 전) 본문으로 참조를 분석해 트리의 프로시저 노드 아래에 붙인다.
		/// </summary>
		public static async Task<SPReferences?> AnalyzeEditorReferencesAsync(WebView2 webView, EditorTabContext context)
		{
			if (context.Type != TreeNodeType.ProcedureNode)
			{
				return null;
			}

			var text = await webView.GetEditorText();
			var references = await Task.Run(() => SPReferenceAnalyzer.Analyze(text, Cache.GetObjectNames(context.Manager), context.ObjectName));

			var node = ResourceManager.FindNode(context.NodePath);
			if (node != null)
			{
				TreeViewManager.ApplyReferences(node, references);
				node.IsExpanded = true;
				Common.RefreshMainWindow();
			}

			var count = references.Tables.Count + references.Views.Count + references.Functions.Count + references.Procedures.Count;
			Common.Log($"참조 분석 - {context.Title}: {count}개", LogType.Info);
			return references;
		}
		#endregion
	}
}
