using AvalonDock.Layout;

using Microsoft.Web.WebView2.Wpf;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views.Controls;

using System.Data;
using System.Text.Json;
using System.Windows;
using System.Windows.Documents;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 에디터/테이블 탭을 실제 WebView2 + Monaco(앱에 포함) + SQL Server로 확인한다.
	/// </summary>
	public class EditorTabTests
	{
		private static async Task<EditorTabContext> OpenEditorAsync(MainWindow window, Func<Task<LayoutDocument?>> open)
		{
			var document = await open();
			Assert.NotNull(document);
			var context = Assert.IsType<EditorTabContext>(((WebView2)document.Content).Tag);
			Assert.True(await context.Loaded.WaitAsync(TimeSpan.FromSeconds(60)), "에디터를 불러오지 못함(WebView2 런타임, 출력 폴더의 Resources/monaco 확인)");
			return context;
		}

		private static string LogText(MainWindow window) => new TextRange(window.StatusTextBlock.Document.ContentStart, window.StatusTextBlock.Document.ContentEnd).Text;

		/// <summary>
		/// 이 앱의 연결이 서버에서 WAITFOR로 기다리기 시작할 때까지 기다린다(편집기 텍스트를 다 읽고 실행이 시작됐다는 뜻).
		/// </summary>
		private static async Task WaitForServerWaitAsync(TempDatabase db)
		{
			var deadline = DateTime.UtcNow.AddSeconds(15);
			while (DateTime.UtcNow < deadline)
			{
				var count = TestSql.Scalar("master", $"SELECT COUNT(*) FROM sys.dm_exec_requests r JOIN sys.dm_exec_sessions s ON s.session_id = r.session_id WHERE s.program_name = N'{SqlManager.ApplicationName}' AND r.database_id = DB_ID(N'{db.Name}') AND r.wait_type = 'WAITFOR'");
				if (Convert.ToInt32(count) > 0)
				{
					return;
				}
				await Task.Delay(100);
			}

			throw new TimeoutException("실행이 시작되지 않았습니다.");
		}

		private static SqlManager Register(string database)
		{
			var connection = TestSql.CreateManager(database);
			ResourceManager.Connections.Add(connection);
			ResourceManager.RegisterConnection(connection);
			return connection;
		}

		[Fact]
		public async Task Editor_LoadsTheBundledMonacoWithoutTheInternet()
		{
			// DB 없이 연다(쿼리 탭은 자동완성 목록만 읽는다).
			var connection = new SqlManager(AuthenticationType.WindowsAuthentication, "offline") { Id = $"offline_{Guid.NewGuid():N}", Database = "db" };
			Cache.Loader = x => x.Id == connection.Id ? new ObjectNames { Tables = ["orders"] } : Cache.DefaultLoader(x);
			try
			{
				await WpfApp.RunAsync(async () =>
				{
					var window = TestWindows.CreateMainWindow();
					try
					{
						ResourceManager.Connections.Add(connection);
						var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenQueryTabAsync(connection, "db"));
						var webView = context.WebView!;

						// 예전에는 Monaco를 CDN(cdnjs)에서 받아, 인터넷이 느리거나 막힌 곳에서는 에디터가 늦게 뜨거나 아예 뜨지 않았다.
						Assert.Equal(WebViewManager.EditorHostName, new Uri(webView.CoreWebView2.Source).Host);
						var resources = JsonSerializer.Deserialize<List<string>>(await webView.CoreWebView2.ExecuteScriptAsync("performance.getEntriesByType('resource').map(x => x.name)"))!;
						Assert.Contains(resources, x => x.EndsWith("/monaco/vs/editor/editor.main.js", StringComparison.Ordinal));
						Assert.All(resources, x => Assert.StartsWith($"https://{WebViewManager.EditorHostName}/", x));
						// 가상 호스트도 https 주소라 SmartScreen이 평판을 묻느라(인터넷 왕복) 탭마다 2초 넘게 걸릴 때가 있었다.
						Assert.False(webView.CoreWebView2.Settings.IsReputationCheckingRequired);

						Assert.Equal(["orders"], await webView.FindCompletions("ord"));
					}
					finally
					{
						TestWindows.Close(window);
					}
				});
			}
			finally
			{
				Cache.Loader = Cache.DefaultLoader;
				Cache.InvalidateConnection(connection.Id);
			}
		}

		[SqlFact]
		public async Task EditorBridge_RoundTripsTrickyText()
		{
			using var db = new TempDatabase();
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenQueryTabAsync(connection, db.Name));

					string[] samples =
					[
						"SELECT 'C:\\temp\\new' AS path",
						"SELECT '\\n is not newline', '\\\\double', 'it''s', \"quoted\"",
						"-- 한글 주석\r\nSELECT N'유니코드 \u2028 구분자'\r\nGO",
						"\tTAB\tSEPARATED\r\n\r\nEND",
					];

					foreach (var sample in samples)
					{
						await context.WebView!.SetEditorText(sample);
						var roundTrip = await context.WebView!.GetEditorText();

						// 예전에는 역슬래시가 이스케이프되지 않아 \t, \n이 탭/줄바꿈으로 바뀌었고 Ctrl+S로 그대로 저장됐다.
						Assert.Equal(SqlScript.NormalizeNewLines(sample), SqlScript.NormalizeNewLines(roundTrip));
					}

					// 이름에 따옴표/역슬래시가 있어도 자동완성 목록 전달이 깨지지 않는다.
					await context.WebView!.SetAutocompleteData(new ObjectNames { Tables = ["we\"ird\\name's"] });
					Assert.Equal(["we\"ird\\name's"], await context.WebView!.FindCompletions("WE"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task Autocomplete_FiltersLargeListsByTheTypedWord()
		{
			using var db = new TempDatabase();
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenQueryTabAsync(connection, db.Name));

					// 개체가 수만 개인 DB. 예전에는 키를 누를 때마다 전부를 Monaco에 넘겨 입력이 버벅였다.
					var names = new ObjectNames
					{
						Tables = [.. Enumerable.Range(0, 30000).Select(i => $"TB_ORDER_{i:00000}"), "orders_archive"],
						Procedures = [.. Enumerable.Range(0, 40000).Select(i => $"USP_RPT_{i:00000}"), "sales.usp_report", "sales.get_orders"],
						Functions = ["fn_tax"]
					};
					await context.WebView!.SetAutocompleteData(names);
					Assert.Equal("70004", await context.WebView!.CoreWebView2.ExecuteScriptAsync("getAutocompleteCount()"));

					// 앞부분이 같은 이름 먼저, 최대 200개.
					var found = await context.WebView!.FindCompletions("usp_rpt_0");
					Assert.Equal(200, found.Count);
					Assert.All(found, x => Assert.StartsWith("USP_RPT_0", x));

					// 가운데가 같은 이름도 찾는다(앞부분이 같은 이름 뒤에).
					Assert.Equal(["orders_archive", "sales.get_orders"], await context.WebView!.FindCompletions("orders"));
					Assert.Equal(["fn_tax()"], await context.WebView!.FindCompletions("fn_"));

					// 'sales.' 뒤에서는 그 스키마의 개체 이름만 넣는다.
					Assert.Equal(["usp_report"], await context.WebView!.FindCompletions("usp", "sales"));
					Assert.Equal(["get_orders", "usp_report"], (await context.WebView!.FindCompletions("", "[sales]")).OrderBy(x => x));

					// 낱말이 없으면 아무것도 넘기지 않는다.
					Assert.Empty(await context.WebView!.FindCompletions(""));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task ProcedureTab_ConvertsOnlyTheHeaderToAlter()
		{
			using var db = new TempDatabase("CREATE PROC dbo.gen AS\r\n-- create procedure 예시\r\nSELECT N'CREATE PROCEDURE dbo.child AS SELECT 1' AS sql_text");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "gen", TreeNodeType.ProcedureNode));

					var text = await context.WebView!.GetEditorText();

					Assert.StartsWith("ALTER PROC dbo.gen AS", text);
					Assert.Contains("-- create procedure 예시", text);
					Assert.Contains("N'CREATE PROCEDURE dbo.child AS SELECT 1'", text);

					// 그대로 저장(Ctrl+S)할 수 있어야 한다. 예전에는 CREATE PROC가 그대로 남아 "이미 있는 개체" 오류가 났다.
					Assert.True(await TabManager.SaveEditorAsync(context.WebView!, context));
					Assert.Equal("CREATE PROCEDURE dbo.child AS SELECT 1", db.Scalar("EXEC dbo.gen"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task SameNameInTwoDatabases_SeparateTabsAndSavesGoToTheirOwnDatabase()
		{
			using var dev = new TempDatabase("CREATE PROCEDURE dbo.usp_x AS SELECT 'dev'");
			using var prod = new TempDatabase("CREATE PROCEDURE dbo.usp_x AS SELECT 'prod'");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = TestSql.CreateManager();
					connection.Database = $"{dev.Name},{prod.Name}";
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);

					var devTab = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, dev.Name, "usp_x", TreeNodeType.ProcedureNode));
					var prodTab = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, prod.Name, "usp_x", TreeNodeType.ProcedureNode));

					// 예전에는 탭을 제목으로만 찾아 두 번째 DB의 같은 이름 개체를 열면 첫 번째 탭이 선택됐다.
					var documents = window.EntryDocumentPane.Children.OfType<LayoutDocument>().ToList();
					Assert.Equal(2, documents.Count);
					Assert.Equal(["usp_x", $"usp_x ({prod.Name})"], documents.Select(x => x.Title));
					Assert.Contains("'prod'", await prodTab.WebView!.GetEditorText());

					// 트리에서 다른 DB를 눌러도(예전에는 공유 연결의 Database가 바뀌었다) 각 탭은 자기 DB에 저장한다.
					var prodTitle = TreeViewManager.FindTitleNode(connection.Id, prod.Name, TreeNodeType.ProcedureNode)!;
					await TreeViewManager.ExpandAsync(prodTitle);

					await devTab.WebView!.SetEditorText("ALTER PROCEDURE dbo.usp_x AS SELECT 'dev changed'");
					Assert.True(await TabManager.SaveEditorAsync(devTab.WebView!, devTab));

					Assert.Equal("dev changed", dev.Scalar("EXEC dbo.usp_x"));
					Assert.Equal("prod", prod.Scalar("EXEC dbo.usp_x"));
					Assert.Equal(string.Empty, connection.CurrentDatabase);

					// 같은 개체를 다시 열면 새 탭이 아니라 기존 탭이 선택된다.
					await window.EntryDocumentPane.OpenObjectTabAsync(connection, dev.Name, "USP_X", TreeNodeType.ProcedureNode);
					Assert.Equal(2, window.EntryDocumentPane.Children.Count);
					Assert.Same(documents[0], window.EntryDocumentPane.SelectedContent);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task Run_ShowsResultsAndHandlesBatches()
		{
			using var db = new TempDatabase();
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenQueryTabAsync(connection, db.Name));

					await context.WebView!.SetEditorText("CREATE TABLE #t (a INT)\nGO\nINSERT #t VALUES (1), (2)\nSELECT a FROM #t ORDER BY a\nSELECT COUNT(*) AS n FROM #t\nPRINT 'done'");
					var result = await TabManager.RunEditorQueryAsync(context.WebView!, context);

					Assert.NotNull(result);
					Assert.False(result.HasError, result.ErrorMessage);
					var ids = window.StatusPanel.Children.OfType<LayoutAnchorable>().Select(x => x.ContentId).ToList();
					Assert.Equal(["LOG", "RESULT_0", "RESULT_1", "MSG"], ids);

					// 'exec'로 시작하는 텍스트도 배치로 실행한다(예전 전용 경로는 기본값 파라미터나 @이름=값 형식에서 실패했다).
					db.Execute("CREATE PROCEDURE dbo.p @a INT, @b NVARCHAR(10) = N'기본' AS SELECT @a AS a, @b AS b");
					await context.WebView!.SetEditorText("exec dbo.p @a = 5");
					var execResult = await TabManager.RunEditorQueryAsync(context.WebView!, context);
					Assert.False(execResult!.HasError, execResult.ErrorMessage);
					Assert.Equal("기본", execResult.Tables.Single().Rows[0]["b"]);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task F6_AnalyzesUnsavedTextIntoTheTree()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.users (id INT)\nGO\nCREATE TABLE dbo.orders (id INT)\nGO\nCREATE PROCEDURE dbo.usp_main AS SELECT * FROM dbo.orders");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var title = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.ProcedureNode)!;
					await TreeViewManager.ExpandAsync(title);
					var node = title.Children.Single();

					var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenTabAsync(node));
					await context.WebView!.SetEditorText("ALTER PROCEDURE dbo.usp_main AS SELECT * FROM dbo.users");

					var references = await TabManager.AnalyzeEditorReferencesAsync(context.WebView!, context);

					Assert.Equal(["users"], references!.Tables);
					Assert.Equal(["users"], node.Children.Select(x => x.Name));
					Assert.True(node.IsExpanded);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task NewQuery_OpensNewTabEachTime()
		{
			using var db = new TempDatabase();
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var databaseNode = ResourceManager.FindNode(TreePath.ForDatabase(connection.Id, db.Name))!;

					await window.RunNodeFunction(ContextMenuFunction.NewQuery, databaseNode);
					await window.RunNodeFunction(ContextMenuFunction.NewQuery, databaseNode);

					var titles = window.EntryDocumentPane.Children.Select(x => x.Title).ToList();
					Assert.Equal(2, titles.Count);
					Assert.All(titles, x => Assert.StartsWith($"{db.Name} : Query", x));
					Assert.Equal(2, titles.Distinct().Count());
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task ClosingTabWhileLoading_DoesNotLogErrors()
		{
			using var db = new TempDatabase("CREATE VIEW dbo.v AS SELECT 1 AS a");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var openTask = window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "v", TreeNodeType.ViewNode);

					var document = window.EntryDocumentPane.Children.OfType<LayoutDocument>().Single();
					var context = (EditorTabContext)((WebView2)document.Content).Tag;
					document.Close();

					await openTask.WaitAsync(TimeSpan.FromSeconds(60));
					Assert.False(await context.Loaded);
					Assert.True(context.IsClosed);
					Assert.DoesNotContain("에디터 초기화 실패", LogText(window));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task TableTab_LoadsEditsSavesAndSurvivesReload()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.[order] (id INT IDENTITY PRIMARY KEY, v NVARCHAR(10), c AS (LEN(v)))\nGO\nINSERT [order] (v) VALUES (N'a'), (N'b')");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var document = await window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "order", TreeNodeType.TableNode);
					var control = Assert.IsType<TableViewControl>(document!.Content);

					// 이름이 예약어(order)여도 열린다. 예전에는 SELECT * FROM order로 구문 오류가 났다.
					Assert.True(await control.InitialLoad.WaitAsync(TimeSpan.FromSeconds(60)));
					Assert.StartsWith("SELECT TOP (1000) * FROM [dbo].[order]", control.LastQuery);
					Assert.Equal("order", control.SelectTableName);
					var table = control.CurrentTable!;
					Assert.Equal(2, table.Rows.Count);

					// 식별/계산 컬럼은 그리드에서 읽기 전용이다.
					Assert.True(control.TableDataGrid.Columns[0].IsReadOnly);
					Assert.False(control.TableDataGrid.Columns[1].IsReadOnly);
					Assert.True(control.TableDataGrid.Columns[2].IsReadOnly);

					table.Rows[0]["v"] = "aa";
					var newRow = table.NewRow();
					newRow["v"] = "new";
					table.Rows.Add(newRow);

					// AvalonDock이 탭 전환 때 Loaded를 다시 올려도 편집 중인 내용이 사라지지 않는다.
					control.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
					WpfApp.DoEvents();
					Assert.Same(table, control.CurrentTable);
					Assert.Equal(DataRowState.Modified, table.Rows[0].RowState);

					var result = await control.SaveAsync();
					Assert.True(result!.Success, result.Message);
					Assert.Equal((1, 1, 0), (result.Inserted, result.Updated, result.Deleted));

					// 저장 후 다시 조회해 서버 값(Identity/계산 컬럼)을 보여주고, 같은 변경이 다시 저장되지 않는다.
					Assert.NotSame(table, control.CurrentTable);
					Assert.Equal([1, 2, 3], control.CurrentTable!.Rows.Cast<DataRow>().Select(x => (int)x["id"]));
					Assert.Equal(3, control.CurrentTable.Rows[2]["c"]);
					var again = await control.SaveAsync();
					Assert.False(again!.HasChanges);
					Assert.Equal(3, db.Scalar("SELECT COUNT(*) FROM [order]"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task TableTab_JoinResultIsShownButNotSaved()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.a (id INT PRIMARY KEY, v INT)\nGO\nCREATE TABLE dbo.b (id INT PRIMARY KEY, w INT)\nGO\nINSERT a VALUES (1, 1)\nINSERT b VALUES (1, 2)");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var document = await window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "a", TreeNodeType.TableNode);
					var control = (TableViewControl)document!.Content;
					Assert.True(await control.InitialLoad.WaitAsync(TimeSpan.FromSeconds(60)));

					// 예전에는 테이블에 없는 컬럼이 섞이면 그리드 자체가 비었다.
					Assert.True(await control.ExecuteQueryAsync("SELECT * FROM a JOIN b ON b.id = a.id"));
					Assert.Equal(["id", "v", "id_2", "w"], control.CurrentTable!.Columns.Cast<DataColumn>().Select(x => x.ColumnName));

					// 조인 결과는 읽기 전용으로 보여 주고 저장하지 않는다(예전에는 첫 FROM의 테이블에 저장하려 했다).
					Assert.Contains("조인", control.SaveUnavailableReason);
					Assert.All(control.TableDataGrid.Columns, x => Assert.True(x.IsReadOnly));
					control.CurrentTable.Rows[0]["v"] = 9;
					Assert.Null(await control.SaveAsync());
					Assert.Equal(1, db.Scalar("SELECT v FROM a"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task TableTab_OtherDatabaseResultIsNotSavedIntoThisDatabase()
		{
			using var dev = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v VARCHAR(10))\nGO\nINSERT t VALUES (1, 'dev')");
			using var prod = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v VARCHAR(10))\nGO\nINSERT t VALUES (1, 'prod')");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(dev.Name);
					var document = await window.EntryDocumentPane.OpenObjectTabAsync(connection, dev.Name, "t", TreeNodeType.TableNode);
					var control = (TableViewControl)document!.Content;
					Assert.True(await control.InitialLoad.WaitAsync(TimeSpan.FromSeconds(60)));

					// 예전에는 DB 부분을 버리고 이 탭의 DB(dev)에서 같은 이름 테이블을 찾아, prod 결과를 고치면 dev의 행이 바뀌었다.
					Assert.True(await control.ExecuteQueryAsync($"SELECT * FROM [{prod.Name}].dbo.t"));
					Assert.Equal("prod", control.CurrentTable!.Rows[0]["v"]);
					Assert.Contains(prod.Name, control.SaveUnavailableReason);
					control.CurrentTable.Rows[0]["v"] = "changed";
					Assert.Null(await control.SaveAsync());
					Assert.Equal("dev", dev.Scalar("SELECT v FROM t"));
					Assert.Equal("prod", prod.Scalar("SELECT v FROM t"));

					// 이 탭의 DB를 적은 조회는 저장할 수 있다.
					Assert.True(await control.ExecuteQueryAsync($"SELECT * FROM [{dev.Name}].dbo.t"));
					Assert.Equal(string.Empty, control.SaveUnavailableReason);
					control.CurrentTable!.Rows[0]["v"] = "dev2";
					Assert.True((await control.SaveAsync())!.Success);
					Assert.Equal("dev2", dev.Scalar("SELECT v FROM t"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task TableTab_SaveConfirmsRowStatesAndStatementsKeepTheGrid()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT IDENTITY PRIMARY KEY, v VARCHAR(10))\nGO\nINSERT t (v) VALUES ('a')");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var document = await window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "t", TreeNodeType.TableNode);
					var control = (TableViewControl)document!.Content;
					Assert.True(await control.InitialLoad.WaitAsync(TimeSpan.FromSeconds(60)));

					var table = control.CurrentTable!;
					var newRow = table.NewRow();
					newRow["v"] = "b";
					table.Rows.Add(newRow);

					Assert.True((await control.SaveAsync())!.Success);

					// 저장 직후 행 상태를 확정한다. 예전에는 다시 조회가 실패하면 '추가됨'으로 남아 Save를 또 누르면 한 번 더 들어갔다.
					Assert.All(table.Rows.Cast<DataRow>(), x => Assert.Equal(DataRowState.Unchanged, x.RowState));
					Assert.Equal(2, db.Scalar("SELECT COUNT(*) FROM t"));

					// 결과가 없는 문장은 로그만 남기고 그리드(와 저장 대상)는 그대로 둔다.
					var current = control.CurrentTable;
					var lastQuery = control.LastQuery;
					Assert.False(await control.ExecuteQueryAsync("UPDATE t SET v = v"));
					Assert.Same(current, control.CurrentTable);
					Assert.Equal(lastQuery, control.LastQuery);
					Assert.Contains("2 rows affected", LogText(window));

					// 테이블 탭에서 BEGIN TRAN만 하면 롤백하고 알린다.
					Assert.False(await control.ExecuteQueryAsync("BEGIN TRAN\nDELETE FROM t"));
					Assert.Equal(2, db.Scalar("SET LOCK_TIMEOUT 1000; SELECT COUNT(*) FROM t"));
					Assert.Contains("롤백", LogText(window));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task CtrlS_SavesOnlyThisObjectAndNeverRunsQueryTabs()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.orders (id INT)\nGO\nINSERT orders VALUES (1)\nGO\nCREATE PROCEDURE dbo.usp_a AS SELECT 'a'\nGO\nCREATE PROCEDURE dbo.usp_b AS SELECT 'b'");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);

					// 예전에는 쿼리 탭에서도 Ctrl+S가 편집기 전체를 실행해, 적어 두기만 한 DELETE가 실행됐다.
					var query = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenQueryTabAsync(connection, db.Name));
					await query.WebView!.SetEditorText("SELECT * FROM orders\r\n-- 나중에 실행할 것\r\nDELETE FROM orders");
					Assert.False(await TabManager.SaveEditorAsync(query.WebView!, query));
					Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM orders"));
					Assert.Contains("쿼리 탭에는 저장(Ctrl+S)할 개체가 없습니다", LogText(window));

					// 개체 탭에서 머리 이름을 다른 개체로 고쳐 쓰면 저장하지 않는다(다른 개체를 바꾸게 된다).
					var tab = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "usp_a", TreeNodeType.ProcedureNode));
					await tab.WebView!.SetEditorText("ALTER PROCEDURE dbo.usp_b AS SELECT 'overwritten'");
					Assert.False(await TabManager.SaveEditorAsync(tab.WebView!, tab));
					Assert.Equal("b", db.Scalar("EXEC dbo.usp_b"));

					await tab.WebView!.SetEditorText("DELETE FROM orders");
					Assert.False(await TabManager.SaveEditorAsync(tab.WebView!, tab));
					Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM orders"));

					await tab.WebView!.SetEditorText("ALTER PROCEDURE dbo.usp_a AS SELECT 'a2'");
					Assert.True(await TabManager.SaveEditorAsync(tab.WebView!, tab));
					Assert.Equal("a2", db.Scalar("EXEC dbo.usp_a"));

					// 정의 뒤에 GO로 적어 둔 문장(테스트용 실행 등)은 저장할 때 실행하지 않는다.
					await tab.WebView!.SetEditorText("ALTER PROCEDURE dbo.usp_a AS SELECT 'a3'\r\nGO\r\nDELETE FROM orders");
					Assert.True(await TabManager.SaveEditorAsync(tab.WebView!, tab));
					Assert.Equal("a3", db.Scalar("EXEC dbo.usp_a"));
					Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM orders"));
					Assert.Contains("2번째", LogText(window));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task RenamedOrLegacyProcedures_OpenReadyToSave()
		{
			// sp_rename(SSMS 이름 바꾸기 포함)한 프로시저는 정의문 머리에 옛 이름이 남아 있다.
			// QUOTED_IDENTIFIER OFF로 만든 프로시저는 그 설정을 붙여야 "문자열"이 그대로 저장된다.
			using var db = new TempDatabase("CREATE PROCEDURE dbo.usp_old AS SELECT 'renamed'\nGO\nEXEC sp_rename 'dbo.usp_old', 'usp_new'\nGO\nCREATE PROCEDURE usp_bare AS SELECT 'bare'\nGO\nSET QUOTED_IDENTIFIER OFF\nGO\nCREATE PROCEDURE dbo.usp_legacy AS SELECT \"legacy\" AS v");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);

					var renamed = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "usp_new", TreeNodeType.ProcedureNode));
					Assert.StartsWith("ALTER PROCEDURE [dbo].[usp_new]", await renamed.WebView!.GetEditorText());
					Assert.True(await TabManager.SaveEditorAsync(renamed.WebView!, renamed));
					Assert.Null(db.Scalar("SELECT OBJECT_ID('dbo.usp_old')"));
					Assert.Equal("renamed", db.Scalar("EXEC dbo.usp_new"));

					// 스키마 없이 만든 개체도 실제 스키마를 붙여 연다(스키마 없는 ALTER는 접속 사용자의 기본 스키마부터 찾는다).
					var bare = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "usp_bare", TreeNodeType.ProcedureNode));
					Assert.StartsWith("ALTER PROCEDURE [dbo].[usp_bare] AS SELECT 'bare'", (await bare.WebView!.GetEditorText()).TrimStart());

					var legacy = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "usp_legacy", TreeNodeType.ProcedureNode));
					var legacyText = SqlScript.NormalizeNewLines(await legacy.WebView!.GetEditorText());
					Assert.StartsWith("SET ANSI_NULLS ON\r\nGO\r\nSET QUOTED_IDENTIFIER OFF\r\nGO\r\n", legacyText);
					Assert.Contains("ALTER PROCEDURE dbo.usp_legacy AS SELECT \"legacy\"", legacyText);
					Assert.True(await TabManager.SaveEditorAsync(legacy.WebView!, legacy));
					Assert.Equal("legacy", db.Scalar("EXEC dbo.usp_legacy"));
					Assert.Equal(false, db.Scalar("SELECT uses_quoted_identifier FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.usp_legacy')"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task Run_TwiceQuickly_RunsOnce_AndCanBeCancelled()
		{
			using var db = new TempDatabase("CREATE TABLE t (a INT)");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var context = await OpenEditorAsync(window, () => window.EntryDocumentPane.OpenQueryTabAsync(connection, db.Name));

					// 예전에는 편집기 텍스트를 읽는(await) 동안 F5를 또 누르면 같은 INSERT가 두 번 실행됐다.
					await context.WebView!.SetEditorText("INSERT t VALUES (1)");
					var first = TabManager.RunEditorQueryAsync(context.WebView!, context);
					var second = TabManager.RunEditorQueryAsync(context.WebView!, context);
					Assert.Null(await second);
					Assert.NotNull(await first);
					Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM t"));
					Assert.False(context.IsRunning);

					// 시간 제한 없이 돌고, 취소(Alt+Break/Ctrl+Break)하면 멈춘다. 열린 트랜잭션은 남지 않는다.
					await context.WebView!.SetEditorText("BEGIN TRAN\nINSERT t VALUES (2)\nWAITFOR DELAY '00:00:30'");
					var running = TabManager.RunEditorQueryAsync(context.WebView!, context);
					Assert.True(context.IsRunning);
					await WaitForServerWaitAsync(db);
					Assert.True(context.CancelRun());
					var cancelled = await running.WaitAsync(TimeSpan.FromSeconds(15));
					Assert.True(cancelled!.IsCancelled);
					Assert.Equal(1, db.Scalar("SET LOCK_TIMEOUT 1000; SELECT COUNT(*) FROM t"));
					Assert.False(context.CancelRun());

					// 실행 중에 탭을 닫아도 멈춘다.
					var closing = TabManager.RunEditorQueryAsync(context.WebView!, context);
					await WaitForServerWaitAsync(db);
					window.EntryDocumentPane.FindTab(context.Key)!.Close();
					Assert.True((await closing.WaitAsync(TimeSpan.FromSeconds(15)))!.IsCancelled);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task FloatingTab_IsStillFoundAndClosed()
		{
			using var db = new TempDatabase("CREATE PROCEDURE dbo.usp_a AS SELECT 1");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = Register(db.Name);
					var first = await window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "usp_a", TreeNodeType.ProcedureNode);

					// 탭을 끌어 띄우면 EntryDocumentPane 밖으로 나간다. 예전에는 다시 열 때 같은 개체의 탭이 하나 더 생겼다.
					first!.Float();
					WpfApp.DoEvents();
					Assert.DoesNotContain(first, window.EntryDocumentPane.Children);

					var again = await window.EntryDocumentPane.OpenObjectTabAsync(connection, db.Name, "usp_a", TreeNodeType.ProcedureNode);
					Assert.Same(first, again);
					Assert.Single(window.EntryDocumentPane.GetAllDocuments());
					Assert.Single(window.EntryDocumentPane.GetConnectionTabs(connection.Id));

					window.EntryDocumentPane.CloseObjectTab(connection.Id, db.Name, TreeNodeType.ProcedureNode, "usp_a");
					Assert.Empty(window.EntryDocumentPane.GetAllDocuments());
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}
}
