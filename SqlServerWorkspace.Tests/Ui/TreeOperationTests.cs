using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

using System.Windows.Controls;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 트리의 이름변경/복제/삭제/새로 만들기/연결 관리. 대화상자 대신 UserPrompt에 답을 넣는다.
	/// </summary>
	public class TreeOperationTests
	{
		private const string Script = """
			CREATE TABLE dbo.users (id INT PRIMARY KEY)
			GO
			CREATE PROCEDURE dbo.usp_a AS SELECT * FROM dbo.users
			GO
			CREATE PROCEDURE dbo.usp_b AS SELECT 2
			GO
			CREATE FUNCTION dbo.fn_tvf() RETURNS TABLE AS RETURN SELECT 1 AS a
			GO
			""";

		private static async Task<(MainWindow Window, SqlManager Connection, TreeNode Procedures)> SetUpAsync(TempDatabase db)
		{
			var window = TestWindows.CreateMainWindow();
			var connection = TestSql.CreateManager(db.Name);
			ResourceManager.Connections.Add(connection);
			ResourceManager.RegisterConnection(connection);

			var procedures = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.ProcedureNode)!;
			await TreeViewManager.ExpandAsync(procedures);
			return (window, connection, procedures);
		}

		[SqlFact]
		public async Task Rename_RefreshesSelectsAndClosesOldTab()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, procedures) = await SetUpAsync(db);
				try
				{
					var node = procedures.Children.Single(x => x.Name == "usp_a");
					window.EntryDocumentPane.Children.Add(new LayoutDocument { Title = "usp_a", ContentId = TabManager.GetTabKey(connection.Id, db.Name, TreeNodeType.ProcedureNode, "usp_a") });
					UserPrompt.AskName = (_, initial) => initial == "usp_a" ? "usp_renamed" : null;

					await window.RunNodeFunction(ContextMenuFunction.Rename, node);

					Assert.Equal(["usp_b", "usp_renamed"], procedures.Children.Select(x => x.Name));
					var renamed = procedures.Children.Single(x => x.Name == "usp_renamed");
					Assert.True(renamed.IsSelected);
					Assert.Same(renamed, window.DatabaseTreeView.SelectedItem);
					Assert.DoesNotContain(window.EntryDocumentPane.Children.OfType<LayoutDocument>(), x => x.Title == "usp_a");
					Assert.Contains("usp_renamed", connection.ForDatabase(db.Name).GetObject("usp_renamed"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task Rename_CancelledOrUnchanged_DoesNothing()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, _, procedures) = await SetUpAsync(db);
				try
				{
					var node = procedures.Children.Single(x => x.Name == "usp_a");

					UserPrompt.AskName = (_, _) => null;
					await window.RunNodeFunction(ContextMenuFunction.Rename, node);
					UserPrompt.AskName = (_, initial) => initial;
					await window.RunNodeFunction(ContextMenuFunction.Rename, node);

					Assert.Equal(["usp_a", "usp_b"], procedures.Children.Select(x => x.Name));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task Duplicate_FromReferenceNode_RefreshesRealListAndOpensEditor()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, procedures) = await SetUpAsync(db);
				try
				{
					// usp_a 아래 참조 노드(users)가 아니라 프로시저 목록 쪽 노드로 복제한다.
					var source = procedures.Children.Single(x => x.Name == "usp_b");
					UserPrompt.AskName = (title, initial) => title == "Duplicate" && initial == "usp_b_copy" ? initial : null;

					await window.RunNodeFunction(ContextMenuFunction.Copy, source);

					Assert.Equal(["usp_a", "usp_b", "usp_b_copy"], procedures.Children.Select(x => x.Name));
					Assert.True(procedures.Children.Single(x => x.Name == "usp_b_copy").IsSelected);
					Assert.NotNull(window.EntryDocumentPane.FindObjectTab(connection.Id, db.Name, TreeNodeType.ProcedureNode, "usp_b_copy"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task Remove_TableValuedFunction_AndConfirmation()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, _) = await SetUpAsync(db);
				try
				{
					var functions = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.FunctionNode)!;
					await TreeViewManager.ExpandAsync(functions);
					var tvf = functions.Children.Single();

					UserPrompt.Confirm = (_, _) => false;
					await window.RunNodeFunction(ContextMenuFunction.Remove, tvf);
					Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.fn_tvf')"));

					// 예전에는 'FN' 형식만 지워서 테이블 반환 함수는 남아 있는데 성공 로그가 찍혔다.
					UserPrompt.Confirm = (message, _) => message.Contains("fn_tvf");
					await window.RunNodeFunction(ContextMenuFunction.Remove, tvf);
					Assert.Null(db.Scalar("SELECT OBJECT_ID('dbo.fn_tvf')"));
					Assert.Empty(functions.Children);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task NewProcedure_InOtherSchema_CreatesSelectsAndOpens()
		{
			using var db = new TempDatabase(Script + "\nCREATE SCHEMA sales");
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, procedures) = await SetUpAsync(db);
				try
				{
					UserPrompt.AskName = (title, _) => title == "New Procedure" ? "sales.usp new" : null;

					await window.RunNodeFunction(ContextMenuFunction.New, procedures);

					var created = procedures.Children.Single(x => x.Name == "sales.usp new");
					Assert.True(created.IsSelected);
					Assert.NotNull(db.Scalar("SELECT OBJECT_ID('sales.[usp new]')"));
					Assert.NotNull(window.EntryDocumentPane.FindObjectTab(connection.Id, db.Name, TreeNodeType.ProcedureNode, "sales.usp new"));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task ExpanderClick_LoadsUnloadedList()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, _) = await SetUpAsync(db);
				try
				{
					var tables = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.TableNode)!;
					ResourceManager.FindNode(tables.ParentPath)!.IsExpanded = true;
					WpfApp.DoEvents();
					var item = TestWindows.FindItem(window.DatabaseTreeView, tables)!;
					Assert.False(tables.IsLoaded);
					var expander = (System.Windows.Controls.Primitives.ToggleButton)item.Template.FindName("Expander", item);

					// 화살표(ToggleButton)를 누르면 IsExpanded가 바뀌고, Expanded 이벤트에서 목록을 읽는다.
					expander.IsChecked = true;
					Assert.True(WpfApp.WaitUntil(() => tables.IsLoaded, 20000));

					Assert.Equal(["users"], tables.Children.Select(x => x.Name));
					Assert.True(tables.IsExpanded);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task AutomationExpand_LoadsUnloadedList()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, _) = await SetUpAsync(db);
				try
				{
					var views = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.ViewNode)!;
					ResourceManager.FindNode(views.ParentPath)!.IsExpanded = true;
					WpfApp.DoEvents();
					var item = TestWindows.FindItem(window.DatabaseTreeView, views)!;
					var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(item);
					var provider = (System.Windows.Automation.Provider.IExpandCollapseProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse);

					// 화면 낭독기/UI 자동화의 Expand도 지연 로딩으로 이어진다(예전에는 "작업을 수행할 수 없습니다" 예외).
					provider.Expand();
					Assert.True(WpfApp.WaitUntil(() => views.IsLoaded, 20000));
					Assert.True(views.IsExpanded);
					Assert.Empty(views.Children);
					Assert.Equal(System.Windows.Automation.ExpandCollapseState.LeafNode, provider.ExpandCollapseState);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task ClickingProcedure_OpensTabAndShowsReferences()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, procedures) = await SetUpAsync(db);
				try
				{
					var node = procedures.Children.Single(x => x.Name == "usp_a");

					await window.ActivateNodeAsync(node);

					Assert.True(node.IsExpanded);
					Assert.Equal(["users"], node.Children.Select(x => x.Name));
					Assert.NotNull(window.EntryDocumentPane.FindObjectTab(connection.Id, db.Name, TreeNodeType.ProcedureNode, "usp_a"));

					// 다시 누르면 같은 탭을 쓰고 참조 목록만 접는다.
					await window.ActivateNodeAsync(node);
					Assert.False(node.IsExpanded);
					Assert.Single(window.EntryDocumentPane.Children);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task RemoveConnection_FromServerNode()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, procedures) = await SetUpAsync(db);
				try
				{
					await window.ActivateNodeAsync(procedures.Children[0]);
					var server = connection.Nodes.Single();

					UserPrompt.Confirm = (_, _) => true;
					await window.RunNodeFunction(ContextMenuFunction.RemoveConnection, server);

					Assert.DoesNotContain(server, ResourceManager.RootNodes);
					Assert.DoesNotContain(connection, ResourceManager.Connections);
					// 그 연결로 열었던 탭도 닫힌다.
					Assert.DoesNotContain(window.EntryDocumentPane.Children.OfType<LayoutDocument>(), x => x.Content != null);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task KeyboardShortcut_F5OnTableRefreshesList()
		{
			using var db = new TempDatabase(Script);
			await WpfApp.RunAsync(async () =>
			{
				var (window, connection, _) = await SetUpAsync(db);
				try
				{
					var tables = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.TableNode)!;
					await TreeViewManager.ExpandAsync(tables);
					db.Execute("CREATE TABLE dbo.added (id INT)");

					var function = TreeViewContextMenu.GetShortcutFunction(System.Windows.Input.Key.F5, System.Windows.Input.ModifierKeys.None, tables.Children[0]);
					await window.RunNodeFunction(function, tables.Children[0]);

					Assert.Equal(["added", "users"], tables.Children.Select(x => x.Name));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}
}
