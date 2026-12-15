using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

using System.Windows.Input;

namespace SqlServerWorkspace.Tests.Unit
{
	public class TreeViewContextMenuTests
	{
		private static TreeNode Node(TreeNodeType type) => new("x", type, "srv_x/db/Title/x");

		[Fact]
		public void ServerNode_HasConnectionManagement()
		{
			// 예전에는 서버 노드에 메뉴가 없어 연결을 지우려면 connection.json을 직접 고쳐야 했다.
			var functions = TreeViewContextMenu.GetMenuItems(Node(TreeNodeType.ServerNode)).Select(x => x.Function).ToList();

			Assert.Equal([ContextMenuFunction.Refresh, ContextMenuFunction.EditConnection, ContextMenuFunction.RemoveConnection], functions);
		}

		[Theory]
		[InlineData(TreeNodeType.DatabaseNode, new[] { ContextMenuFunction.NewQuery, ContextMenuFunction.Refresh })]
		[InlineData(TreeNodeType.TableTitleNode, new[] { ContextMenuFunction.NewTable, ContextMenuFunction.Refresh })]
		[InlineData(TreeNodeType.ProcedureTitleNode, new[] { ContextMenuFunction.New, ContextMenuFunction.Refresh })]
		[InlineData(TreeNodeType.TableNode, new[] { ContextMenuFunction.Open, ContextMenuFunction.Edit, ContextMenuFunction.Rename })]
		[InlineData(TreeNodeType.ViewNode, new[] { ContextMenuFunction.Open, ContextMenuFunction.Copy, ContextMenuFunction.Rename, ContextMenuFunction.Remove })]
		[InlineData(TreeNodeType.ProcedureNode, new[] { ContextMenuFunction.Open, ContextMenuFunction.Refresh, ContextMenuFunction.Copy, ContextMenuFunction.Rename, ContextMenuFunction.Remove })]
		[InlineData(TreeNodeType.None, new ContextMenuFunction[0])]
		public void MenuItems(TreeNodeType type, ContextMenuFunction[] expected)
		{
			Assert.Equal(expected, TreeViewContextMenu.GetMenuItems(Node(type)).Select(x => x.Function));
		}

		[Fact]
		public void MenuHeaders_ShowShortcuts()
		{
			Assert.Contains(TreeViewContextMenu.GetMenuItems(Node(TreeNodeType.ProcedureNode)), x => x.Header == "Rename (F2)");
			Assert.Contains(TreeViewContextMenu.GetMenuItems(Node(TreeNodeType.DatabaseNode)), x => x.Header == "New Query (Ctrl+N)");
		}

		[Theory]
		[InlineData(Key.F2, ModifierKeys.None, TreeNodeType.ProcedureNode, ContextMenuFunction.Rename)]
		[InlineData(Key.F2, ModifierKeys.None, TreeNodeType.DatabaseNode, ContextMenuFunction.None)]
		[InlineData(Key.Delete, ModifierKeys.None, TreeNodeType.ViewNode, ContextMenuFunction.Remove)]
		[InlineData(Key.Delete, ModifierKeys.None, TreeNodeType.ServerNode, ContextMenuFunction.None)]
		[InlineData(Key.F5, ModifierKeys.None, TreeNodeType.ServerNode, ContextMenuFunction.Refresh)]
		[InlineData(Key.F5, ModifierKeys.None, TreeNodeType.TableNode, ContextMenuFunction.Refresh)]
		[InlineData(Key.Enter, ModifierKeys.None, TreeNodeType.TableTitleNode, ContextMenuFunction.Open)]
		[InlineData(Key.D, ModifierKeys.Control, TreeNodeType.ProcedureNode, ContextMenuFunction.Copy)]
		[InlineData(Key.D, ModifierKeys.Control, TreeNodeType.TableNode, ContextMenuFunction.None)]
		[InlineData(Key.N, ModifierKeys.Control, TreeNodeType.DatabaseNode, ContextMenuFunction.NewQuery)]
		[InlineData(Key.N, ModifierKeys.Control, TreeNodeType.TableTitleNode, ContextMenuFunction.NewTable)]
		[InlineData(Key.N, ModifierKeys.Control, TreeNodeType.TableNode, ContextMenuFunction.NewTable)]
		[InlineData(Key.N, ModifierKeys.Control, TreeNodeType.FunctionTitleNode, ContextMenuFunction.New)]
		[InlineData(Key.N, ModifierKeys.Control, TreeNodeType.ProcedureNode, ContextMenuFunction.New)]
		[InlineData(Key.N, ModifierKeys.Control, TreeNodeType.ServerNode, ContextMenuFunction.None)]
		[InlineData(Key.N, ModifierKeys.None, TreeNodeType.ProcedureNode, ContextMenuFunction.None)]
		[InlineData(Key.F5, ModifierKeys.Shift, TreeNodeType.ProcedureNode, ContextMenuFunction.None)]
		[InlineData(Key.D, ModifierKeys.Control | ModifierKeys.Shift, TreeNodeType.ProcedureNode, ContextMenuFunction.None)]
		public void Shortcuts(Key key, ModifierKeys modifiers, TreeNodeType type, ContextMenuFunction expected)
		{
			Assert.Equal(expected, TreeViewContextMenu.GetShortcutFunction(key, modifiers, Node(type)));
		}

		[Theory]
		[InlineData(TreeNodeType.ViewNode, "CREATE VIEW [sales].[my view]")]
		[InlineData(TreeNodeType.FunctionNode, "CREATE FUNCTION [sales].[my view] ()")]
		[InlineData(TreeNodeType.ProcedureNode, "CREATE PROCEDURE [sales].[my view]")]
		public void NewObjectTemplates_QuoteNames(TreeNodeType type, string expectedStart)
		{
			Assert.StartsWith(expectedStart, TreeViewContextMenu.GetNewObjectTemplate(type, new SqlObjectName("sales", "my view")));
		}
	}
}
