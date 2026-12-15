using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

using System.IO;

namespace SqlServerWorkspace.Tests.Unit
{
	/// <summary>
	/// 연결 → 트리 노드 구성과 connection.json 저장. 모두 설정에 DB를 적은 연결이라 서버에 접속하지 않는다.
	/// </summary>
	public class ResourceManagerTests : IDisposable
	{
		public ResourceManagerTests()
		{
			WpfApp.Run(Reset);
		}

		public void Dispose()
		{
			WpfApp.Run(Reset);
		}

		private static void Reset()
		{
			ResourceManager.RootNodes.Clear();
			ResourceManager.Connections.Clear();
			ResourceManager.LoadErrors.Clear();
			File.Delete(AppPaths.ConnectionFile);
			ResourceManager.SaveConnectionInfo();
		}

		private static SqlManager AddSqlConnection(string server = "srv", string database = "db1,db2", string user = "sa")
		{
			var connection = new SqlManager(AuthenticationType.SqlServerAuthentication, server) { User = user, Password = "pw", Database = database };
			ResourceManager.AddConnection(connection);
			return connection;
		}

		[Fact]
		public void AppPaths_PointToIsolatedTestDirectory()
		{
			WpfApp.Run(() =>
			{
				// 테스트가 실제 사용자 설정을 건드리지 않는지 확인한다.
				Assert.StartsWith(Infrastructure.TestEnvironment.DataDirectory, AppPaths.ConnectionFile);
				Assert.StartsWith(Infrastructure.TestEnvironment.DataDirectory, AppPaths.WebViewRootDirectory);
			});
		}

		[Fact]
		public void SqlAuthentication_ServerThenConfiguredDatabases()
		{
			WpfApp.Run(() =>
			{
				var connection = AddSqlConnection();

				var server = Assert.Single(ResourceManager.RootNodes);
				Assert.Equal(TreeNodeType.ServerNode, server.Type);
				Assert.Equal("srv (sa)", server.Name);
				Assert.Equal(TreePath.Root(connection.Id), server.Path);
				Assert.True(server.IsLoaded);
				Assert.True(server.IsExpanded);

				Assert.Equal(["db1", "db2"], server.Children.Select(x => x.Name));
				foreach (var database in server.Children)
				{
					Assert.Equal(TreeNodeType.DatabaseNode, database.Type);
					Assert.True(database.IsLoaded);
					Assert.Equal(["Table", "View", "Function", "Procedure"], database.Children.Select(x => x.Name));
					Assert.All(database.Children, x => Assert.Equal(database.Name, x.GetDatabaseName()));
					Assert.All(database.Children, x => Assert.True(x.CanExpand));
				}
			});
		}

		[Fact]
		public void WindowsAuthentication_SameStructureAsSqlAuthentication()
		{
			WpfApp.Run(() =>
			{
				// 예전에는 Windows 인증만 DB 노드가 최상위라 경로/참조 분석/External Explorer가 어긋났다.
				var connection = new SqlManager(AuthenticationType.WindowsAuthentication, @"pc\SQLEXPRESS") { Database = "AppDb" };
				ResourceManager.AddConnection(connection);

				var server = Assert.Single(ResourceManager.RootNodes);
				Assert.Equal(TreeNodeType.ServerNode, server.Type);
				Assert.Equal(@"pc\SQLEXPRESS", server.Name);

				var database = Assert.Single(server.Children);
				Assert.Equal("AppDb", database.Name);
				Assert.Equal(TreePath.ForDatabase(connection.Id, "AppDb"), database.Path);
				Assert.Same(connection, ResourceManager.GetSqlManager(database.Children[0]));
			});
		}

		[Fact]
		public void FindNode_AndManagersFromNode()
		{
			WpfApp.Run(() =>
			{
				var connection = AddSqlConnection(database: "db/1");
				var titlePath = TreePath.ForTitle(connection.Id, "db/1", TreePath.ProcedureTitle);

				var title = ResourceManager.FindNode(titlePath);

				Assert.NotNull(title);
				Assert.Equal(TreeNodeType.ProcedureTitleNode, title.Type);
				Assert.Same(title, ResourceManager.FindNode(titlePath.ToUpperInvariant()));
				Assert.Null(ResourceManager.FindNode(titlePath + "/missing"));
				Assert.Null(ResourceManager.FindNode(string.Empty));

				Assert.Same(connection, ResourceManager.GetSqlManager(title));
				var databaseManager = ResourceManager.GetDatabaseManager(title)!;
				Assert.Equal("db/1", databaseManager.CurrentDatabase);
				Assert.Equal(string.Empty, connection.CurrentDatabase);
			});
		}

		[Fact]
		public void ConnectionIds_AreUniqueForSameServer()
		{
			WpfApp.Run(() =>
			{
				for (int i = 0; i < 30; i++)
				{
					AddSqlConnection(server: "same");
				}

				Assert.Equal(30, ResourceManager.Connections.Select(x => x.Id).Distinct().Count());
			});
		}

		[Fact]
		public void SaveAndLoad_PreservesConfiguredDatabases()
		{
			WpfApp.Run(() =>
			{
				var connection = AddSqlConnection(database: "db1,db2");

				// 탭/트리 작업은 사본의 CurrentDatabase만 바꾼다. 예전에는 원본 Database를 덮어써 설정이 망가졌다.
				_ = connection.ForDatabase("db1");
				AddSqlConnection(server: "other", database: "x");

				ResourceManager.LoadConnectionInfo();

				Assert.Equal(["db1,db2", "x"], ResourceManager.Connections.Select(x => x.Database));
				Assert.Equal(2, ResourceManager.RootNodes.Count);
				Assert.Equal(["db1", "db2"], ResourceManager.RootNodes[0].Children.Select(x => x.Name));
			});
		}

		[Fact]
		public void RemoveConnection_RemovesNodesAndPersists()
		{
			WpfApp.Run(() =>
			{
				var first = AddSqlConnection(server: "a");
				var second = AddSqlConnection(server: "b");

				ResourceManager.RemoveConnection(first);

				Assert.Equal(["b (sa)"], ResourceManager.RootNodes.Select(x => x.Name));
				Assert.Same(second, Assert.Single(ResourceManager.Connections));

				ResourceManager.LoadConnectionInfo();
				Assert.Equal(["b"], ResourceManager.Connections.Select(x => x.Server));
			});
		}

		[Fact]
		public void UpdateConnection_KeepsPositionAndPersists()
		{
			WpfApp.Run(() =>
			{
				AddSqlConnection(server: "a");
				var middle = AddSqlConnection(server: "b");
				AddSqlConnection(server: "c");

				ResourceManager.UpdateConnection(middle, AuthenticationType.WindowsAuthentication, "b2", "dbx", string.Empty, string.Empty);

				Assert.Equal(["a (sa)", "b2", "c (sa)"], ResourceManager.RootNodes.Select(x => x.Name));
				Assert.Equal(["dbx"], ResourceManager.RootNodes[1].Children.Select(x => x.Name));
				Assert.Same(ResourceManager.RootNodes[1], middle.Nodes.Single());

				ResourceManager.LoadConnectionInfo();
				Assert.Equal(["a", "b2", "c"], ResourceManager.Connections.Select(x => x.Server));
				Assert.Equal(AuthenticationType.WindowsAuthentication, ResourceManager.Connections[1].AuthenticationType);
			});
		}

		[Fact]
		public void BrokenConnectionFile_IsReportedAndKeptAsBackup()
		{
			WpfApp.Run(() =>
			{
				// 쉼표 하나 같은 손 편집 실수. 예전에는 빈 목록으로 시작해 연결을 하나 추가하는 순간 원래 연결이 모두 사라졌다.
				const string broken = """[{"AuthenticationType":1,"Server":"keep-me","Database":"db"},]""";
				File.WriteAllText(AppPaths.ConnectionFile, broken);
				var directory = Path.GetDirectoryName(AppPaths.ConnectionFile)!;
				var before = Directory.GetFiles(directory, "connection.json.broken-*").ToHashSet();

				ResourceManager.LoadConnectionInfo();

				Assert.Empty(ResourceManager.RootNodes);
				Assert.Contains(ResourceManager.LoadErrors, x => x.Contains("connection.json") && x.Contains("보관"));
				var backup = Assert.Single(Directory.GetFiles(directory, "connection.json.broken-*"), x => !before.Contains(x));
				try
				{
					Assert.Equal(broken, File.ReadAllText(backup));

					// 새로 추가한 연결은 저장되고, 원래 내용은 보관본에 그대로 있다.
					AddSqlConnection(server: "new-one");
					Assert.Contains("new-one", File.ReadAllText(AppPaths.ConnectionFile));
					Assert.Equal(broken, File.ReadAllText(backup));
				}
				finally
				{
					File.Delete(backup);
				}
			});
		}

		[Fact]
		public void UnreadableConnectionFile_IsNotOverwritten()
		{
			WpfApp.Run(() =>
			{
				const string original = """[{"AuthenticationType":1,"Server":"keep-me","Database":"db"}]""";
				File.WriteAllText(AppPaths.ConnectionFile, original);
				try
				{
					// 다른 프로그램이 파일을 잠근 상태(읽기 실패)를 빈 목록으로 보고 덮어쓰면 연결이 모두 사라진다.
					using (new FileStream(AppPaths.ConnectionFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
					{
						ResourceManager.LoadConnectionInfo();
					}

					Assert.True(ResourceManager.IsConnectionSaveBlocked);
					Assert.Contains(ResourceManager.LoadErrors, x => x.Contains("connection.json"));

					AddSqlConnection(server: "new-one");
					Assert.Equal(original, File.ReadAllText(AppPaths.ConnectionFile));
				}
				finally
				{
					ResourceManager.LoadConnectionInfo();
					Assert.False(ResourceManager.IsConnectionSaveBlocked);
				}
			});
		}

		[SqlFact]
		public async Task RefreshServer_KeepsConfiguredDatabaseList()
		{
			// 예전에는 서버 노드에서 F5를 누르면 설정한 DB 목록을 무시하고 서버의 DB를 모두 보여줬다.
			using var db = new TempDatabase();
			await WpfApp.RunAsync(async () =>
			{
				var connection = TestSql.CreateManager();
				connection.Database = db.Name;
				ResourceManager.Connections.Add(connection);
				ResourceManager.RegisterConnection(connection);
				var server = connection.Nodes.Single();

				await TreeViewManager.RefreshAsync(server);

				Assert.Equal([db.Name], server.Children.Select(x => x.Name));
			});
		}

		[Fact]
		public void TreeViewManager_FindTitleNode_And_CanonicalPath()
		{
			WpfApp.Run(() =>
			{
				var connection = AddSqlConnection(database: "db1");
				var title = TreeViewManager.FindTitleNode(connection.Id, "db1", TreeNodeType.ViewNode)!;

				Assert.Equal(TreeNodeType.ViewTitleNode, title.Type);

				// 프로시저 아래 참조 노드도 원래 목록 위치로 해석된다.
				var reference = new TreeNode("v1", TreeNodeType.ViewNode, TreePath.Combine(TreePath.ForObject(connection.Id, "db1", "Procedure", "usp"), "v1"));
				Assert.Equal(TreePath.Combine(title.Path, "v1"), TreeViewManager.GetCanonicalPath(reference));
			});
		}
	}
}
