using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

using System.Collections.ObjectModel;

namespace SqlServerWorkspace.Tests.Unit
{
	public class TreeNodeTests
	{
		private static TreeNode Node(string name, TreeNodeType type, string? parentPath = null)
		{
			return new TreeNode(name, type, parentPath == null ? TreePath.Root(name) : TreePath.Combine(parentPath, name));
		}

		/// <summary>
		/// 서버 → DB → (Table: orders, users) (Procedure: usp_orders(참조: users), usp_misc(참조: orders → 하위 참조 audit))
		/// </summary>
		private static (TreeNode Server, TreeNode Database, TreeNode Tables, TreeNode Procedures) BuildTree()
		{
			var server = Node("srv_x", TreeNodeType.ServerNode);
			var database = Node("db", TreeNodeType.DatabaseNode, server.Path);
			var tables = Node("Table", TreeNodeType.TableTitleNode, database.Path);
			var procedures = Node("Procedure", TreeNodeType.ProcedureTitleNode, database.Path);

			tables.Children.Add(Node("orders", TreeNodeType.TableNode, tables.Path));
			tables.Children.Add(Node("users", TreeNodeType.TableNode, tables.Path));

			var uspOrders = Node("usp_orders", TreeNodeType.ProcedureNode, procedures.Path);
			uspOrders.Children.Add(Node("users", TreeNodeType.TableNode, uspOrders.Path));

			var uspMisc = Node("usp_misc", TreeNodeType.ProcedureNode, procedures.Path);
			var nested = Node("usp_nested", TreeNodeType.ProcedureNode, uspMisc.Path);
			nested.Children.Add(Node("audit", TreeNodeType.TableNode, nested.Path));
			uspMisc.Children.Add(Node("orders", TreeNodeType.TableNode, uspMisc.Path));
			uspMisc.Children.Add(nested);

			procedures.Children.Add(uspOrders);
			procedures.Children.Add(uspMisc);

			database.Children.Add(tables);
			database.Children.Add(procedures);
			server.Children.Add(database);

			return (server, database, tables, procedures);
		}

		private static IEnumerable<TreeNode> Flatten(TreeNode node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));

		[Fact]
		public void ApplyFilter_NoKeywords_ShowsEverything()
		{
			var (server, _, _, _) = BuildTree();
			foreach (var node in Flatten(server))
			{
				node.IsVisible = false;
			}

			Assert.True(server.ApplyFilter([]));
			Assert.All(Flatten(server), x => Assert.True(x.IsVisible));
		}

		[Fact]
		public void ApplyFilter_StructureNodesAlwaysVisible()
		{
			var (server, database, tables, procedures) = BuildTree();

			server.ApplyFilter(["no-match-at-all"]);

			Assert.True(server.IsVisible);
			Assert.True(database.IsVisible);
			Assert.True(tables.IsVisible);
			Assert.True(procedures.IsVisible);
			Assert.All(tables.Children, x => Assert.False(x.IsVisible));
		}

		[Fact]
		public void ApplyFilter_MatchesObjectNamesCaseInsensitively()
		{
			var (server, _, tables, _) = BuildTree();

			server.ApplyFilter(["ORDERS"]);

			Assert.True(tables.Children.Single(x => x.Name == "orders").IsVisible);
			Assert.False(tables.Children.Single(x => x.Name == "users").IsVisible);
		}

		[Fact]
		public void ApplyFilter_MatchedProcedureShowsWholeReferenceSubtree()
		{
			var (server, _, _, procedures) = BuildTree();

			server.ApplyFilter(["usp_misc"]);

			var uspMisc = procedures.Children.Single(x => x.Name == "usp_misc");
			Assert.True(uspMisc.IsVisible);
			Assert.All(Flatten(uspMisc), x => Assert.True(x.IsVisible));
			Assert.False(procedures.Children.Single(x => x.Name == "usp_orders").IsVisible);
		}

		[Fact]
		public void ApplyFilter_MatchingReferenceKeepsItsProcedureVisible()
		{
			var (server, _, _, procedures) = BuildTree();

			server.ApplyFilter(["audit"]);

			var uspMisc = procedures.Children.Single(x => x.Name == "usp_misc");
			Assert.True(uspMisc.IsVisible);
			Assert.True(uspMisc.Children.Single(x => x.Name == "usp_nested").IsVisible);
			Assert.False(uspMisc.Children.Single(x => x.Name == "orders").IsVisible);
		}

		[Fact]
		public void ApplyFilter_AnyOfMultipleKeywords()
		{
			var (server, _, tables, _) = BuildTree();

			server.ApplyFilter(["xyz", "users"]);

			Assert.True(tables.Children.Single(x => x.Name == "users").IsVisible);
			Assert.False(tables.Children.Single(x => x.Name == "orders").IsVisible);
		}

		[Fact]
		public void ApplyFilter_RemovingKeywordsRestoresVisibility()
		{
			var (server, _, _, _) = BuildTree();

			server.ApplyFilter(["users"]);
			server.ApplyFilter([]);

			Assert.All(Flatten(server), x => Assert.True(x.IsVisible));
		}

		[Theory]
		[InlineData(TreeNodeType.ServerNode, true)]
		[InlineData(TreeNodeType.DatabaseNode, true)]
		[InlineData(TreeNodeType.TableTitleNode, true)]
		[InlineData(TreeNodeType.ViewTitleNode, true)]
		[InlineData(TreeNodeType.FunctionTitleNode, true)]
		[InlineData(TreeNodeType.ProcedureTitleNode, true)]
		[InlineData(TreeNodeType.ProcedureNode, true)]
		[InlineData(TreeNodeType.TableNode, false)]
		[InlineData(TreeNodeType.ViewNode, false)]
		[InlineData(TreeNodeType.FunctionNode, false)]
		public void IsLazy_And_InitialCanExpand(TreeNodeType type, bool isLazy)
		{
			var node = new TreeNode("x", type, "srv/db/x");

			Assert.Equal(isLazy, node.IsLazy);
			Assert.Equal(isLazy, node.CanExpand);
		}

		[Fact]
		public void CanExpand_FalseAfterLoadingNothing_TrueWithChildren()
		{
			var node = new TreeNode("View", TreeNodeType.ViewTitleNode, "srv/db/View");

			node.IsLoaded = true;
			Assert.False(node.CanExpand);

			node.Children.Add(new TreeNode("v", TreeNodeType.ViewNode, "srv/db/View/v"));
			Assert.True(node.CanExpand);
		}

		[Fact]
		public void CanExpand_RaisesChangeNotifications()
		{
			var node = new TreeNode("View", TreeNodeType.ViewTitleNode, "srv/db/View");
			var changes = new List<string?>();
			node.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

			node.IsLoaded = true;
			node.Children.Add(new TreeNode("v", TreeNodeType.ViewNode, "srv/db/View/v"));
			node.Children = new ObservableCollection<TreeNode>();

			Assert.True(changes.Count(x => x == nameof(TreeNode.CanExpand)) >= 3);
			Assert.Contains(nameof(TreeNode.Children), changes);
		}

		[Fact]
		public void ReplacedChildren_StopRaisingFromOldCollection()
		{
			var node = new TreeNode("View", TreeNodeType.ViewTitleNode, "srv/db/View") { IsLoaded = true };
			var old = node.Children;
			node.Children = new ObservableCollection<TreeNode>();

			var changes = 0;
			node.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(TreeNode.CanExpand) ? 1 : 0;
			old.Add(new TreeNode("v", TreeNodeType.ViewNode, "srv/db/View/v"));

			Assert.Equal(0, changes);
			Assert.False(node.CanExpand);
		}

		[Fact]
		public void SettingSameValue_DoesNotRaise()
		{
			var node = new TreeNode("x", TreeNodeType.TableNode, "srv/db/Table/x");
			var raised = 0;
			node.PropertyChanged += (_, _) => raised++;

			node.Name = "x";
			node.IsExpanded = false;
			node.IsVisible = true;
			node.IsSelected = false;

			Assert.Equal(0, raised);
		}

		[Fact]
		public void PathHelpers_UseEscapedSegments()
		{
			var path = TreePath.ForObject("srv_ab12", "db/1", TreePath.ViewTitle, "v/2");
			var node = new TreeNode("v/2", TreeNodeType.ViewNode, path);

			Assert.Equal("srv_ab12", node.ConnectionId);
			Assert.Equal("db/1", node.GetDatabaseName());
			Assert.Equal(TreePath.ForTitle("srv_ab12", "db/1", TreePath.ViewTitle), node.ParentPath);
			Assert.Equal("View", node.GetParentName());
		}

		[Theory]
		[InlineData(TreeNodeType.TableTitleNode, true, true)]
		[InlineData(TreeNodeType.DatabaseNode, true, false)]
		[InlineData(TreeNodeType.ProcedureNode, false, false)]
		public void Classification(TreeNodeType type, bool isStructure, bool isTitle)
		{
			var node = new TreeNode("x", type, "srv/db/x");

			Assert.Equal(isStructure, node.IsStructureNode);
			Assert.Equal(isTitle, node.IsTitleNode);
			Assert.Equal(!isStructure, node.IsObjectNode);
		}
	}
}
