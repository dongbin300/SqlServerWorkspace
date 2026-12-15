using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.Json;

namespace SqlServerWorkspace
{
	public class Settings
	{
		public Rectangle WindowPosition { get; set; }
		public string WindowState { get; set; } = "Normal";
		public string ExternalExplorerSearchDirectory { get; set; } = string.Empty;
		public string ExternalExplorerSearchFilePattern { get; set; } = string.Empty;
		public string ExternalExplorerSearchProcedurePattern { get; set; } = string.Empty;
	}

	public static class ResourceManager
	{
		/* Connection */
		static string lastSavedSettingsJson = string.Empty;
		public static List<SqlManager> Connections = [];
		public static Settings Settings = new();

		/// <summary>
		/// 트리뷰가 바인딩하는 단일 루트 컬렉션.
		/// 예전 <c>ConnectionsNodes</c>는 접근할 때마다 새 LINQ 객체를 만들어
		/// 갱신 때마다 ItemsSource가 재할당되고 컨테이너가 전부 다시 생성됐다.
		/// </summary>
		public static readonly ObservableCollection<TreeNode> RootNodes = [];

		private static readonly Random random = new();
		private static readonly string Code = "1234567890qwertyuiopasdfghjklzxcvbnmQWERTYUIOPASDFGHJKLZXCVBNM";

		/// <summary>
		/// 시작 시점에는 로그 패널이 아직 없으므로, 실패 내용을 모아 두었다가 창이 뜬 뒤에 출력한다.
		/// </summary>
		public static readonly List<string> LoadErrors = [];

		/* Icon Resource */
		public static readonly string ServerIcon = "M6 3h4v1H6V3zm0 6h4v1H6V9zm0 2h4v1H6v-1zm9.14 5H.86l1.25-5H4V2a.95.95 0 0 1 .078-.383c.052-.12.123-.226.211-.32a.922.922 0 0 1 .32-.219A1.01 1.01 0 0 1 5 1h6a.95.95 0 0 1 .383.078c.12.052.226.123.32.211a.922.922 0 0 1 .219.32c.052.125.078.256.078.391v9h1.89l1.25 5zM5 13h6V2H5v11zm8.86 2l-.75-3H12v2H4v-2H2.89l-.75 3h11.72z";
		public static readonly string ServerIconColor = "#07FC38";
		public static readonly string DatabaseIcon = "M13 3.5C13 2.119 10.761 1 8 1S3 2.119 3 3.5c0 .04.02.077.024.117H3v8.872l.056.357C3.336 14.056 5.429 15 8 15c2.571 0 4.664-.944 4.944-2.154l.056-.357V3.617h-.024c.004-.04.024-.077.024-.117zM8 2.032c2.442 0 4 .964 4 1.468s-1.558 1.468-4 1.468S4 4 4 3.5s1.558-1.468 4-1.468zm4 10.458l-.03.131C11.855 13.116 10.431 14 8 14s-3.855-.884-3.97-1.379L4 12.49v-7.5A7.414 7.414 0 0 0 8 6a7.414 7.414 0 0 0 4-1.014v7.504z";
		public static readonly string DatabaseIconColor = "#FFFF00";
		public static readonly string TableIcon = "M13.5 2h-12l-.5.5v11l.5.5h12l.5-.5v-11l-.5-.5zM2 3h11v1H2V3zm7 4H6V5h3v2zm0 1v2H6V8h3zM2 5h3v2H2V5zm0 3h3v2H2V8zm0 5v-2h3v2H2zm4 0v-2h3v2H6zm7 0h-3v-2h3v2zm0-3h-3V8h3v2zm-3-3V5h3v2h-3z";
		public static readonly string TableIconColor = "#00A2E8";
		public static readonly string ViewIcon = "M14 5H2V3h12v2zm0 4H2V7h12v2zM2 13h12v-2H2v2z";
		public static readonly string ViewIconColor = "#FFDF00";
		public static readonly string FunctionIcon = "M13.51 4l-5-3h-1l-5 3-.49.86v6l.49.85 5 3h1l5-3 .49-.85v-6L13.51 4zm-6 9.56l-4.5-2.7V5.7l4.5 2.45v5.41zM3.27 4.7l4.74-2.84 4.74 2.84-4.74 2.59L3.27 4.7zm9.74 6.16l-4.5 2.7V8.15l4.5-2.45v5.16z";
		public static readonly string FunctionIconColor = "#CC96F8";
		public static readonly string ProcedureIcon = "M9.1 4.4L8.6 2H7.4l-.5 2.4-.7.3-2-1.3-.9.8 1.3 2-.2.7-2.4.5v1.2l2.4.5.3.8-1.3 2 .8.8 2-1.3.8.3.4 2.3h1.2l.5-2.4.8-.3 2 1.3.8-.8-1.3-2 .3-.8 2.3-.4V7.4l-2.4-.5-.3-.8 1.3-2-.8-.8-2 1.3-.7-.2zM9.4 1l.5 2.4L12 2.1l2 2-1.4 2.1 2.4.4v2.8l-2.4.5L14 12l-2 2-2.1-1.4-.5 2.4H6.6l-.5-2.4L4 13.9l-2-2 1.4-2.1L1 9.4V6.6l2.4-.5L2.1 4l2-2 2.1 1.4.4-2.4h2.8zm.6 7c0 1.1-.9 2-2 2s-2-.9-2-2 .9-2 2-2 2 .9 2 2zM8 9c.6 0 1-.4 1-1s-.4-1-1-1-1 .4-1 1 .4 1 1 1z";
		public static readonly string ProcedureIconColor = "#FEFEFE";

		/* Option */
		public static JsonSerializerOptions options = new() { WriteIndented = true };

		public static void Init()
		{
			AppPaths.MigrateLegacyFiles();

			LoadSettings();
			LoadConnectionInfo();
		}

		public static SqlManager? GetSqlManager(string id)
		{
			return Connections.Find(x => x.Id.Equals(id, StringComparison.Ordinal));
		}

		/// <summary>
		/// 노드 경로의 첫 구간(연결 Id)으로 연결을 찾는다. 반환값은 DB가 정해지지 않은 원본 연결이다.
		/// DB 작업에는 GetDatabaseManager를 쓴다.
		/// </summary>
		public static SqlManager? GetSqlManager(TreeNode treeNode)
		{
			return GetSqlManager(treeNode.ConnectionId);
		}

		/// <summary>
		/// 노드가 속한 DB로 접속하는 연결 사본. 서버 노드처럼 DB가 없으면 DB 없이 접속한다.
		/// </summary>
		public static SqlManager? GetDatabaseManager(TreeNode treeNode)
		{
			return GetSqlManager(treeNode)?.ForDatabase(treeNode.GetDatabaseName());
		}

		/// <summary>
		/// 경로로 노드를 찾는다. 시각 트리 탐색과 달리 가상화 상태에 영향을 받지 않는다.
		/// </summary>
		public static TreeNode? FindNode(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return null;
			}

			foreach (var rootNode in RootNodes)
			{
				var found = FindNode(rootNode, path);
				if (found != null)
				{
					return found;
				}
			}

			return null;
		}

		private static TreeNode? FindNode(TreeNode node, string path)
		{
			if (node.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
			{
				return node;
			}

			// 경로가 이 노드 아래가 아니면 내려가지 않는다. 참조 노드까지 있는 큰 트리에서 불필요한 탐색을 줄인다.
			if (!path.StartsWith(node.Path + TreePath.Separator, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}

			foreach (var child in node.Children)
			{
				var found = FindNode(child, path);
				if (found != null)
				{
					return found;
				}
			}

			return null;
		}

		public static void LoadSettings()
		{
			var settingsText = SafeFile.TryReadAllText(AppPaths.SettingsFile);

			if (string.IsNullOrEmpty(settingsText))
			{
				Settings = new Settings();
				return;
			}

			try
			{
				Settings = JsonSerializer.Deserialize<Settings>(settingsText) ?? new Settings();
				lastSavedSettingsJson = JsonSerializer.Serialize(Settings, options);
			}
			catch (JsonException)
			{
				// 다른 인스턴스가 쓰는 도중에 읽었거나 파일이 깨진 경우 기본값으로 시작한다.
				Settings = new Settings();
			}
		}

		/// <summary>
		/// connection.json을 읽지 못했고 원본을 보관하지도 못했을 때 true. 그 상태로 저장하면 원래 연결 목록이 사라지므로 저장하지 않는다.
		/// </summary>
		public static bool IsConnectionSaveBlocked { get; private set; }

		public static void LoadConnectionInfo()
		{
			RootNodes.Clear();
			Connections = [];
			IsConnectionSaveBlocked = false;

			var path = AppPaths.ConnectionFile;
			var connectionInfoText = SafeFile.TryReadAllText(path);

			if (connectionInfoText == null)
			{
				if (File.Exists(path))
				{
					// 다른 프로그램이 잠갔거나 권한이 없어 못 읽은 파일을 빈 목록으로 덮어쓰면 연결이 모두 사라진다.
					IsConnectionSaveBlocked = true;
					LoadErrors.Add("connection.json을 읽지 못했습니다(다른 프로그램이 사용 중이거나 권한이 없습니다). 원래 목록을 지키기 위해 이번 실행에서는 연결 목록을 저장하지 않습니다.");
				}
				return;
			}

			if (string.IsNullOrWhiteSpace(connectionInfoText))
			{
				return;
			}

			try
			{
				Connections = (JsonSerializer.Deserialize<IEnumerable<SqlManager>>(connectionInfoText) ?? [])
					.Where(x => x != null)
					.ToList();
			}
			catch (JsonException ex)
			{
				// 예전에는 빈 목록으로 시작해, 연결을 하나 추가하는 순간 깨진 파일(쉼표 하나 등)의 연결이 모두 사라졌다.
				Connections = [];
				var backup = BackUpBrokenFile(path);
				if (backup != null)
				{
					LoadErrors.Add($"connection.json을 읽지 못했습니다: {ex.Message}{Environment.NewLine}원본은 {backup}에 보관했습니다. 고친 뒤 connection.json으로 되돌리면 다시 읽습니다.");
				}
				else
				{
					IsConnectionSaveBlocked = true;
					LoadErrors.Add($"connection.json을 읽지 못했습니다: {ex.Message}{Environment.NewLine}원래 목록을 지키기 위해 이번 실행에서는 연결 목록을 저장하지 않습니다. 파일을 고친 뒤 다시 실행하세요.");
				}
				return;
			}

			foreach (var connection in Connections)
			{
				if (connection.IsPasswordUnreadable)
				{
					LoadErrors.Add($"[{connection.DisplayName}] 저장된 비밀번호를 이 PC/Windows 계정에서 풀 수 없습니다. 서버 노드의 Edit Connection에서 비밀번호를 다시 입력하세요.");
				}

				AttachConnection(connection, LoadErrors);
			}

			// 예전 파일의 평문 비밀번호는 바로 암호화해 다시 저장한다.
			if (Connections.Any(x => x.HasLegacyPlainPassword))
			{
				SaveConnectionInfo();
			}
		}

		/// <summary>
		/// 새 연결을 목록과 트리에 추가하고 저장한다.
		/// </summary>
		public static void AddConnection(SqlManager connection)
		{
			Connections.Add(connection);
			RegisterConnection(connection);
			SaveConnectionInfo();
		}

		/// <summary>
		/// 새로 추가한 연결을 즉시 트리에 반영한다.
		/// 예전에는 저장만 하고 노드를 만들지 않아 앱을 다시 켜야 보였다.
		/// </summary>
		public static void RegisterConnection(SqlManager connection)
		{
			List<string> errors = [];

			AttachConnection(connection, errors);

			foreach (var error in errors)
			{
				Common.Log(error, LogType.Error);
			}
		}

		/// <summary>
		/// 연결을 트리와 connection.json에서 지운다. 예전에는 UI로 지울 방법이 없어 파일을 직접 고쳐야 했다.
		/// </summary>
		public static void RemoveConnection(SqlManager connection)
		{
			foreach (var node in connection.Nodes)
			{
				RootNodes.Remove(node);
			}
			connection.Nodes.Clear();

			Connections.Remove(connection);
			Cache.InvalidateConnection(connection.Id);
			SaveConnectionInfo();
		}

		/// <summary>
		/// 바꾼 설정이 같은 서버/계정을 가리키는지(DB 목록이나 비밀번호만 바뀌었는지).
		/// </summary>
		public static bool IsSameConnectionTarget(SqlManager connection, AuthenticationType authenticationType, string server, string user)
		{
			return connection.AuthenticationType == authenticationType
				&& string.Equals(connection.Server, server, StringComparison.OrdinalIgnoreCase)
				&& string.Equals(connection.User, user, StringComparison.Ordinal);
		}

		/// <summary>
		/// 연결 설정을 바꾸고 트리를 다시 만든다. 트리에서의 위치는 유지한다.
		/// 서버/인증/계정이 바뀌면 새 Id를 준다. 예전에는 Id를 유지해서, 서버를 prod에서 dev로 바꾼 뒤 트리에서 개체를 열면
		/// 탭 키가 같은 예전 탭(여전히 prod에 연결된)이 열려 저장이 prod로 나갔다. 열린 탭은 호출부에서 먼저 닫는다.
		/// 비밀번호를 넣지 않았으면(풀지 못한 비밀번호를 그대로 둔 경우 포함) 저장된 값을 유지한다.
		/// </summary>
		/// <returns>Id를 유지했으면(같은 서버/계정) true</returns>
		public static bool UpdateConnection(SqlManager connection, AuthenticationType authenticationType, string server, string database, string user, string password)
		{
			var keepId = IsSameConnectionTarget(connection, authenticationType, server, user);
			var index = connection.Nodes.Count > 0 ? RootNodes.IndexOf(connection.Nodes[0]) : -1;

			foreach (var node in connection.Nodes)
			{
				RootNodes.Remove(node);
			}
			connection.Nodes.Clear();
			Cache.InvalidateConnection(connection.Id);

			connection.AuthenticationType = authenticationType;
			connection.Server = server;
			connection.Database = database;
			connection.User = user;
			if (!string.Equals(connection.Password, password, StringComparison.Ordinal))
			{
				connection.Password = password;
			}

			List<string> errors = [];
			AttachConnection(connection, errors, index, keepId);
			foreach (var error in errors)
			{
				Common.Log(error, LogType.Error);
			}

			SaveConnectionInfo();
			return keepId;
		}

		/// <summary>
		/// 연결 하나를 트리에 붙인다. 인증 방식과 관계없이 항상 서버 → 데이터베이스 순서다.
		/// 예전에는 Windows 인증만 DB 노드가 최상위여서, DB를 비워 두면 경로가 깨지고(Table을 DB 이름으로 읽음)
		/// 여러 DB를 쓸 수 없었으며, 참조 분석/External Explorer가 그 연결을 찾지 못했다.
		/// </summary>
		private static void AttachConnection(SqlManager connection, List<string> errors, int index = -1, bool keepId = false)
		{
			if (!keepId || string.IsNullOrEmpty(connection.Id))
			{
				string id;
				do
				{
					id = $"{connection.Server}_{random.Next(Code, 4)}";
				} while (Connections.Any(x => x != connection && x.Id.Equals(id, StringComparison.Ordinal)));

				connection.Id = id;
			}

			connection.Nodes.Clear();

			TreeNode serverNode;
			try
			{
				serverNode = TreeViewManager.CreateServerNode(connection);
			}
			catch (Exception ex)
			{
				// 서버 한 곳 때문에 앱 시작 자체가 실패하면 안 된다.
				errors.Add($"[{connection.Server}] 연결 실패: {ex.Message}");
				serverNode = new TreeNode(connection.DisplayName, TreeNodeType.ServerNode, TreePath.Root(connection.Id), ServerIcon, ServerIconColor);
			}

			connection.Nodes.Add(serverNode);

			if (index >= 0 && index <= RootNodes.Count)
			{
				RootNodes.Insert(index, serverNode);
			}
			else
			{
				RootNodes.Add(serverNode);
			}

			if (!serverNode.IsLoaded)
			{
				// 데이터베이스 목록은 서버 응답을 기다려야 한다.
				// 여기서 기다리면 창이 뜨는 것 자체가 늦어지므로(접속 실패 시 수십 초) 백그라운드로 돌린다.
				_ = TreeViewManager.ExpandAsync(serverNode);
			}
		}

		public static void SaveSettings()
		{
			var json = JsonSerializer.Serialize(Settings, options);

			// 3초마다 호출되므로 내용이 그대로면 디스크를 건드리지 않는다.
			// 인스턴스를 여러 개 띄웠을 때 쓰기 충돌 자체를 줄이는 효과가 있다.
			if (json.Equals(lastSavedSettingsJson, StringComparison.Ordinal))
			{
				return;
			}

			if (SafeFile.TryWriteAllText(AppPaths.SettingsFile, json, out var error))
			{
				lastSavedSettingsJson = json;
				return;
			}

			// 저장 실패 때문에 앱이 죽으면 안 된다. 다음 주기에 다시 시도한다.
			Debug.WriteLine($"settings.json 저장 실패: {error}");
		}

		/// <summary>
		/// 연결 목록을 저장한다. 연결을 추가/수정/삭제할 때만 부른다.
		/// (비밀번호 암호화 결과가 매번 달라 내용 비교로 쓰기를 건너뛸 수 없다)
		/// </summary>
		public static void SaveConnectionInfo()
		{
			if (IsConnectionSaveBlocked)
			{
				Common.Log("connection.json을 읽지 못한 상태라 연결 목록을 저장하지 않았습니다. 파일을 고친 뒤 다시 실행하세요.", LogType.Error);
				return;
			}

			var json = JsonSerializer.Serialize<IEnumerable<SqlManager>>(Connections, options);

			if (SafeFile.TryWriteAllText(AppPaths.ConnectionFile, json, out var error))
			{
				return;
			}

			Common.Log($"connection.json 저장 실패: {error}", LogType.Error);
		}

		/// <summary>
		/// 읽지 못한 파일을 옆에 보관한다(connection.json.broken-날짜시각). 보관하지 못하면 null.
		/// </summary>
		private static string? BackUpBrokenFile(string path)
		{
			try
			{
				var backup = $"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
				File.Copy(path, backup, true);
				return backup;
			}
			catch
			{
				return null;
			}
		}

		public static string Next(this Random random, string str)
		{
			return str[random.Next(str.Length)].ToString();
		}

		public static string Next(this Random random, string str, int count)
		{
			string result = string.Empty;
			for (int i = 0; i < count; i++)
			{
				result += random.Next(str);
			}
			return result;
		}
	}
}
