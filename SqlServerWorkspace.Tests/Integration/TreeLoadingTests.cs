using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

namespace SqlServerWorkspace.Tests.Integration
{
	/// <summary>
	/// 트리 지연 로딩. 실제 앱처럼 UI 스레드에서 돌려 await 이후 노드 갱신이 UI 스레드에서 일어나게 한다.
	/// </summary>
	public class TreeLoadingTests : IDisposable
	{
		private const string Script = """
			CREATE TABLE dbo.orders (id INT PRIMARY KEY)
			GO
			CREATE TABLE dbo.users (id INT PRIMARY KEY)
			GO
			CREATE VIEW dbo.v_orders AS SELECT id FROM dbo.orders
			GO
			CREATE FUNCTION dbo.fn_x() RETURNS INT AS BEGIN RETURN 1 END
			GO
			CREATE PROCEDURE dbo.usp_child AS SELECT * FROM dbo.users
			GO
			CREATE PROCEDURE dbo.usp_main AS
			-- SELECT * FROM users (주석은 참조가 아니다)
			SELECT * FROM dbo.orders o JOIN dbo.v_orders v ON v.id = o.id
			SELECT dbo.fn_x()
			EXEC dbo.usp_child
			GO
			""";

		private readonly TempDatabase db;
		private SqlManager connection = default!;

		public TreeLoadingTests()
		{
			db = TestSql.IsAvailable ? new TempDatabase(Script) : null!;
			WpfApp.Run(() =>
			{
				ResourceManager.RootNodes.Clear();
				ResourceManager.Connections.Clear();
				if (TestSql.IsAvailable)
				{
					connection = TestSql.CreateManager(db.Name);
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);
				}
			});
		}

		public void Dispose()
		{
			WpfApp.Run(() =>
			{
				ResourceManager.RootNodes.Clear();
				ResourceManager.Connections.Clear();
			});
			db?.Dispose();
		}

		private TreeNode Title(string title) => ResourceManager.FindNode(TreePath.ForTitle(connection.Id, db.Name, title))!;

		[SqlFact]
		public async Task TitleNodes_LoadEachKindOnExpand()
		{
			await WpfApp.RunAsync(async () =>
			{
				var tables = Title(TreePath.TableTitle);
				Assert.False(tables.IsLoaded);
				Assert.True(tables.CanExpand);

				await TreeViewManager.ExpandAsync(tables);

				Assert.True(tables.IsLoaded);
				Assert.True(tables.IsExpanded);
				Assert.False(tables.IsLoading);
				Assert.Equal(["orders", "users"], tables.Children.Select(x => x.Name));
				Assert.Equal("2", tables.Badge);
				Assert.All(tables.Children, x => Assert.Equal(TreeNodeType.TableNode, x.Type));
				Assert.All(tables.Children, x => Assert.Equal(db.Name, x.GetDatabaseName()));

				await TreeViewManager.ExpandAsync(Title(TreePath.ViewTitle));
				await TreeViewManager.ExpandAsync(Title(TreePath.FunctionTitle));
				await TreeViewManager.ExpandAsync(Title(TreePath.ProcedureTitle));

				Assert.Equal(["v_orders"], Title(TreePath.ViewTitle).Children.Select(x => x.Name));
				Assert.Equal(["fn_x"], Title(TreePath.FunctionTitle).Children.Select(x => x.Name));
				Assert.Equal(["usp_child", "usp_main"], Title(TreePath.ProcedureTitle).Children.Select(x => x.Name));
			});
		}

		[SqlFact]
		public async Task ExpandingAList_PrefetchesNamesAndRefreshUpdatesOnlyThatKind()
		{
			await WpfApp.RunAsync(async () =>
			{
				var manager = connection.ForDatabase(db.Name);
				Assert.False(Cache.Contains(manager));

				await TreeViewManager.ExpandAsync(Title(TreePath.ProcedureTitle));

				// 예전에는 처음 프로시저를 펼치거나(참조 분석) 탭을 열 때 개체 이름 전체를 그 자리에서 읽어 기다렸다.
				Assert.True(WpfApp.WaitUntil(() => Cache.Contains(manager), 20000));
				Assert.Equal(["orders", "users"], Cache.GetObjectNames(manager).Tables);

				// 목록을 새로고침하면 캐시의 그 종류만 바뀐다(캐시를 버리지 않는다).
				db.Execute("CREATE PROCEDURE dbo.usp_new AS SELECT 1");
				await TreeViewManager.RefreshAsync(Title(TreePath.ProcedureTitle));
				Assert.True(Cache.Contains(manager));
				Assert.Contains("usp_new", Cache.GetObjectNames(manager).Procedures);
				Assert.Equal("3", Title(TreePath.ProcedureTitle).Badge);
			});
		}

		[SqlFact]
		public async Task EmptyList_IsLoadedOnceAndHidesExpander()
		{
			await WpfApp.RunAsync(async () =>
			{
				db.Execute("DROP VIEW dbo.v_orders");
				var views = Title(TreePath.ViewTitle);

				await TreeViewManager.ExpandAsync(views);

				Assert.True(views.IsLoaded);
				Assert.Empty(views.Children);
				// 예전에는 자식 수로만 판단해 빈 목록을 누를 때마다 다시 조회했다.
				Assert.False(views.CanExpand);
			});
		}

		[SqlFact]
		public async Task ConcurrentLoads_ShareOneQuery()
		{
			await WpfApp.RunAsync(async () =>
			{
				var procedures = Title(TreePath.ProcedureTitle);

				var first = TreeViewManager.LoadChildrenAsync(procedures);
				var second = TreeViewManager.LoadChildrenAsync(procedures);

				Assert.Same(first, second);
				Assert.True(procedures.IsLoading);
				Assert.True(await first);
				Assert.False(procedures.IsLoading);
			});
		}

		[SqlFact]
		public async Task Toggle_CollapsesAndReexpandsWithoutReloading()
		{
			await WpfApp.RunAsync(async () =>
			{
				var tables = Title(TreePath.TableTitle);
				await TreeViewManager.ToggleAsync(tables);
				var children = tables.Children;

				await TreeViewManager.ToggleAsync(tables);
				Assert.False(tables.IsExpanded);

				await TreeViewManager.ToggleAsync(tables);
				Assert.True(tables.IsExpanded);
				Assert.Same(children, tables.Children);
			});
		}

		[SqlFact]
		public async Task Refresh_MergesKeepingStateOfExistingNodes()
		{
			await WpfApp.RunAsync(async () =>
			{
				var procedures = Title(TreePath.ProcedureTitle);
				await TreeViewManager.ExpandAsync(procedures);
				var main = procedures.Children.Single(x => x.Name == "usp_main");
				await TreeViewManager.ExpandAsync(main);
				main.IsSelected = true;

				db.Execute("CREATE PROCEDURE dbo.usp_added AS SELECT 1");
				db.Execute("DROP PROCEDURE dbo.usp_child");
				await TreeViewManager.RefreshAsync(procedures);

				Assert.Equal(["usp_added", "usp_main"], procedures.Children.Select(x => x.Name));
				// 남아 있는 노드는 같은 객체라 펼침/선택/참조가 그대로다.
				Assert.Same(main, procedures.Children.Single(x => x.Name == "usp_main"));
				Assert.True(main.IsExpanded);
				Assert.True(main.IsSelected);
				Assert.NotEmpty(main.Children);
			});
		}

		[SqlFact]
		public async Task ProcedureReferences_ComeFromTheDatabaseDefinition()
		{
			await WpfApp.RunAsync(async () =>
			{
				var procedures = Title(TreePath.ProcedureTitle);
				await TreeViewManager.ExpandAsync(procedures);
				var main = procedures.Children.Single(x => x.Name == "usp_main");
				Assert.True(main.CanExpand);

				await TreeViewManager.ToggleAsync(main);

				Assert.True(main.IsExpanded);
				Assert.Equal(
					[(TreeNodeType.TableNode, "orders"), (TreeNodeType.ViewNode, "v_orders"), (TreeNodeType.FunctionNode, "fn_x"), (TreeNodeType.ProcedureNode, "usp_child")],
					main.Children.Select(x => (x.Type, x.Name)));
				Assert.All(main.Children, x => Assert.Equal(main.Path, x.ParentPath));

				// 참조된 프로시저도 펼치면 그 프로시저의 참조가 나온다(호출 관계 따라가기).
				var child = main.Children.Single(x => x.Type == TreeNodeType.ProcedureNode);
				await TreeViewManager.ExpandAsync(child);
				Assert.Equal(["users"], child.Children.Select(x => x.Name));
			});
		}

		[SqlFact]
		public async Task RefreshOnObjectNode_RefreshesItsList()
		{
			await WpfApp.RunAsync(async () =>
			{
				var tables = Title(TreePath.TableTitle);
				await TreeViewManager.ExpandAsync(tables);

				db.Execute("CREATE TABLE dbo.zzz (id INT)");
				await TreeViewManager.RefreshAsync(tables.Children[0]);

				Assert.Contains("zzz", tables.Children.Select(x => x.Name));
			});
		}

		[SqlFact]
		public async Task DatabaseRefresh_RebuildsTitlesAndInvalidatesCache()
		{
			await WpfApp.RunAsync(async () =>
			{
				var database = ResourceManager.FindNode(TreePath.ForDatabase(connection.Id, db.Name))!;
				var manager = connection.ForDatabase(db.Name);
				Assert.DoesNotContain("new_table", Cache.GetObjectNames(manager).Tables);
				await TreeViewManager.ExpandAsync(Title(TreePath.TableTitle));

				db.Execute("CREATE TABLE dbo.new_table (id INT)");
				await TreeViewManager.RefreshAsync(database);

				Assert.True(database.IsExpanded);
				Assert.All(database.Children, x => Assert.False(x.IsLoaded));
				Assert.Contains("new_table", Cache.GetObjectNames(manager).Tables);
			});
		}

		[SqlFact]
		public async Task ServerWithoutConfiguredDatabases_ListsDatabasesAndMerges()
		{
			await WpfApp.RunAsync(async () =>
			{
				var server = TestSql.CreateManager();
				ResourceManager.Connections.Add(server);
				ResourceManager.RegisterConnection(server);
				var serverNode = server.Nodes.Single();

				// 연결을 붙이면 백그라운드로 DB 목록을 읽기 시작한다.
				Assert.True(WpfApp.WaitUntil(() => serverNode.IsLoaded, 20000));
				Assert.True(serverNode.IsExpanded);
				var databaseNode = serverNode.Children.Single(x => x.Name == db.Name);
				Assert.Equal(TreeNodeType.DatabaseNode, databaseNode.Type);
				Assert.Equal(4, databaseNode.Children.Count);

				databaseNode.IsExpanded = true;
				await TreeViewManager.RefreshAsync(serverNode);

				Assert.Same(databaseNode, serverNode.Children.Single(x => x.Name == db.Name));
				Assert.True(databaseNode.IsExpanded);
			});
		}

		[SqlFact]
		public async Task UnreachableServer_FailsWithoutHanging()
		{
			await WpfApp.RunAsync(async () =>
			{
				var broken = new SqlManager(AuthenticationType.SqlServerAuthentication, "127.0.0.1,1") { User = "x", Password = "y" };
				ResourceManager.Connections.Add(broken);
				ResourceManager.RegisterConnection(broken);
				var serverNode = broken.Nodes.Single();

				Assert.True(WpfApp.WaitUntil(() => !serverNode.IsLoading, 30000));
				Assert.False(serverNode.IsLoaded);
				Assert.False(serverNode.IsExpanded);
				// 다시 펼칠 수 있게 화살표는 남는다.
				Assert.True(serverNode.CanExpand);
				await Task.CompletedTask;
			});
		}

		[SqlFact]
		public async Task LoadingUnknownConnection_ReturnsFalse()
		{
			await WpfApp.RunAsync(async () =>
			{
				var orphan = new TreeNode("Table", TreeNodeType.TableTitleNode, TreePath.ForTitle("nobody_1234", "db", "Table"));

				Assert.False(await TreeViewManager.LoadChildrenAsync(orphan));
				await TreeViewManager.ExpandAsync(orphan);
				Assert.False(orphan.IsExpanded);
			});
		}
	}
}
