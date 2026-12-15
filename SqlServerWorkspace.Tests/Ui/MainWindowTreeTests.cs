using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

using System.Collections.ObjectModel;
using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 실제 MainWindow를 띄워(화면 밖) 트리 동작을 확인한다. DB 없이 노드를 직접 넣는다.
	/// </summary>
	public class MainWindowTreeTests
	{
		[Fact]
		public void Virtualization_RealizesOnlyVisibleItems()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_v", ("db", "Procedure", 3000));
					WpfApp.DoEvents();

					var realized = TestWindows.Descendants<TreeViewItem>(window.DatabaseTreeView).Count();

					// 예전에는 App.xaml의 ScrollViewer 템플릿이 CanContentScroll을 넘기지 않아 3000개가 전부 만들어졌다.
					Assert.InRange(realized, 1, 300);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void Template_HasHeaderPartForHierarchicalVirtualization()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_h", ("db", "Table", 3));
					WpfApp.DoEvents();

					var item = TestWindows.FindItem(window.DatabaseTreeView, server)!;
					Assert.NotNull(item.Template.FindName("PART_Header", item));

					// 예전 템플릿은 PART_Header가 없어 가상화 계산에 머리글 높이가 0으로 들어갔다.
					var sizes = ((IHierarchicalVirtualizationAndScrollInfo)item).HeaderDesiredSizes;
					Assert.True(sizes.PixelSize.Height > 0);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void Expander_FollowsCanExpand()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_e", ("db", "Table", 2));
					var database = server.Children[0];
					var unloadedView = database.Children.Single(x => x.Name == "View");
					var loadedTable = database.Children.Single(x => x.Name == "Table");
					WpfApp.DoEvents();

					Visibility ExpanderVisibility(TreeNode node)
					{
						var item = TestWindows.FindItem(window.DatabaseTreeView, node)!;
						return ((ToggleButton)item.Template.FindName("Expander", item)).Visibility;
					}

					// 아직 읽지 않은 목록도 화살표가 보여야 펼칠 수 있다는 것을 안다.
					Assert.Equal(Visibility.Visible, ExpanderVisibility(unloadedView));
					Assert.Equal(Visibility.Visible, ExpanderVisibility(loadedTable));
					Assert.Equal(Visibility.Collapsed, ExpanderVisibility(loadedTable.Children[0]));

					unloadedView.IsLoaded = true;
					WpfApp.DoEvents();
					Assert.Equal(Visibility.Collapsed, ExpanderVisibility(unloadedView));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void SelectedNode_IsHighlighted()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_s", ("db", "Table", 2));
					var table = server.Children[0].Children[0].Children[1];
					WpfApp.DoEvents();

					var item = TestWindows.FindItem(window.DatabaseTreeView, table)!;
					var border = (Border)item.Template.FindName("Bd", item);
					var before = (border.Background as SolidColorBrush)?.Color;

					table.IsSelected = true;
					WpfApp.DoEvents();

					var selectedBrush = (SolidColorBrush)Application.Current.Resources["SelectedBackground"];
					Assert.Equal(selectedBrush.Color, ((SolidColorBrush)border.Background).Color);
					Assert.NotEqual(selectedBrush.Color, before);
					Assert.Same(table, window.DatabaseTreeView.SelectedItem);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void Click_TogglesAndDoubleClickDoesNotCollapseAgain()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_c", ("db", "Table", 2));
					var database = server.Children[0];
					database.IsExpanded = false;
					WpfApp.DoEvents();
					var item = TestWindows.FindItem(window.DatabaseTreeView, database)!;

					// 한 번 클릭 → 펼침, 선택
					TestWindows.Click(item);
					WpfApp.DoEvents();
					Assert.True(database.IsExpanded);
					Assert.True(database.IsSelected);

					// 더블클릭(첫 클릭 + 두 번째 클릭) → 한 번만 토글. 예전에는 두 번 토글돼 열자마자 닫혔다.
					TestWindows.Click(item, 1);
					TestWindows.Click(item, 2);
					WpfApp.DoEvents();
					Assert.False(database.IsExpanded);

					TestWindows.Click(item, 1);
					TestWindows.Click(item, 2);
					WpfApp.DoEvents();
					Assert.True(database.IsExpanded);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void KeywordFilter_SplitsBySemicolonAndRestores()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_f", ("db", "Procedure", 20));
					var procedures = server.Children[0].Children.Single(x => x.Name == "Procedure").Children;

					window.AddKeyword("obj_0001 ; obj_0002;;obj_0001");

					Assert.Equal(["obj_0001", "obj_0002"], window.Keywords);
					Assert.Equal(2, window.KeywordCardsPanel.Children.Count);
					Assert.Equal(["obj_0001", "obj_0002"], procedures.Where(x => x.IsVisible).Select(x => x.Name));

					window.RemoveKeyword("obj_0001");
					Assert.Equal(["obj_0002"], procedures.Where(x => x.IsVisible).Select(x => x.Name));

					window.RemoveKeyword("obj_0002");
					Assert.All(procedures, x => Assert.True(x.IsVisible));
					Assert.Empty(window.KeywordCardsPanel.Children);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void KeywordFilter_RemovesHiddenNodesFromTheVirtualizedList()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_fv", ("db", "Procedure", 3000));
					var title = server.Children[0].Children.Single(x => x.Name == "Procedure");
					WpfApp.DoEvents();

					// 컨테이너는 재사용되므로(Recycling) 매번 다시 찾는다.
					ItemCollection TitleItems() => TestWindows.FindItem(window.DatabaseTreeView, title)!.Items;
					Assert.Equal(3000, TitleItems().Count);

					window.AddKeyword("obj_2999");
					WpfApp.DoEvents();

					// 예전에는 숨긴 항목을 높이 0으로만 만들어, 가상화 패널이 화면을 채우려고 숨긴 항목의 컨테이너를 전부(3000개) 만들었다.
					// 프로시저 4만 개에서는 필터 한 번에 수십 초 동안 창이 멈췄다.
					Assert.Equal(["obj_2999"], TitleItems().Cast<TreeNode>().Select(x => x.Name));
					Assert.InRange(TestWindows.Descendants<TreeViewItem>(window.DatabaseTreeView).Count(), 1, 50);
					Assert.NotNull(TestWindows.FindItem(window.DatabaseTreeView, title.Children[2999]));

					// 거른 목록에서도 코드로 선택할 수 있다(순서는 거른 뒤 목록 기준).
					window.SelectNode(title.Children[2999]);
					WpfApp.DoEvents();
					Assert.Same(title.Children[2999], window.DatabaseTreeView.SelectedItem);

					window.RemoveKeyword("obj_2999");
					WpfApp.DoEvents();

					Assert.Equal(3000, TitleItems().Count);
					Assert.Null(CollectionViewSource.GetDefaultView(title.Children).Filter);
					Assert.InRange(TestWindows.Descendants<TreeViewItem>(window.DatabaseTreeView).Count(), 1, 300);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void KeywordFilter_AppliesToListsLoadedLaterAndKeepsReferencesOfMatchedProcedures()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_fl", ("db", "Procedure", 10));
					var database = server.Children[0];
					var procedures = database.Children.Single(x => x.Name == "Procedure");
					var matched = procedures.Children[3];
					matched.Children = new ObservableCollection<TreeNode>([new TreeNode("orders", TreeNodeType.TableNode, TreePath.Combine(matched.Path, "orders"))]);
					matched.IsLoaded = true;
					matched.IsExpanded = true;
					WpfApp.DoEvents();

					window.AddKeyword("obj_0003");

					// 필터를 켠 뒤에 다른 목록을 읽어 왔다(LoadChildrenAsync는 끝나면 Refresh를 부른다).
					var tables = database.Children.Single(x => x.Name == "Table");
					tables.Children = new ObservableCollection<TreeNode>(Enumerable.Range(0, 10).Select(i => TreeViewManager.CreateObjectNode(tables.Path, $"obj_{i:0000}", TreeNodeType.TableNode)));
					tables.IsLoaded = true;
					tables.IsExpanded = true;
					window.Refresh();
					WpfApp.DoEvents();

					Assert.Equal(["obj_0003"], TestWindows.FindItem(window.DatabaseTreeView, tables)!.Items.Cast<TreeNode>().Select(x => x.Name));
					Assert.Equal(["obj_0003"], TestWindows.FindItem(window.DatabaseTreeView, procedures)!.Items.Cast<TreeNode>().Select(x => x.Name));
					// 키워드에 걸린 프로시저의 참조 항목은 이름이 달라도 같이 보인다.
					Assert.Equal(["orders"], TestWindows.FindItem(window.DatabaseTreeView, matched)!.Items.Cast<TreeNode>().Select(x => x.Name));
					// 골격(서버/DB/타이틀)은 걸러도 남는다.
					Assert.Equal(4, TestWindows.FindItem(window.DatabaseTreeView, database)!.Items.Count);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void TitleBadge_ShowsCountNextToTheName()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_b", ("db", "Table", 3));
					var database = server.Children[0];
					var tables = database.Children.Single(x => x.Name == "Table");
					WpfApp.DoEvents();

					TextBlock Badge(TreeNode node)
					{
						var item = TestWindows.FindItem(window.DatabaseTreeView, node)!;
						var header = (FrameworkElement)item.Template.FindName("PART_Header", item);
						return TestWindows.Descendants<TextBlock>(header).Single(x => BindingOperations.GetBinding(x, TextBlock.TextProperty)?.Path.Path == nameof(TreeNode.Badge));
					}

					// 비어 있으면 자리를 차지하지 않는다.
					Assert.Equal(Visibility.Collapsed, Badge(tables).Visibility);

					tables.Badge = "12,345";
					WpfApp.DoEvents();

					Assert.Equal(Visibility.Visible, Badge(tables).Visibility);
					Assert.Equal("12,345", Badge(tables).Text);
					Assert.Equal(Visibility.Collapsed, Badge(database).Visibility);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void StatusBar_ShowsRunningActivitiesAndTheLastResult()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var running = ((SolidColorBrush)Application.Current.Resources["RunningBackground"]).Color;
					Assert.Equal("준비", window.StatusBarText.Text);

					var first = Common.BeginActivity("usp_x 실행", isCancellable: true);
					// 실행(F5)에는 시간 제한이 없어서, 오래 걸리면 멈춘 것인지 일하는 중인지 알 수 없었다.
					Assert.StartsWith("usp_x 실행 중…", window.StatusBarText.Text);
					Assert.Contains("Alt+Break", window.StatusBarText.Text);
					Assert.Equal(running, ((SolidColorBrush)window.StatusBarBorder.Background).Color);

					var second = Common.BeginActivity("Table 목록 읽기");
					Assert.StartsWith("Table 목록 읽기 중…", window.StatusBarText.Text);
					Assert.Contains("(외 1개)", window.StatusBarText.Text);
					Assert.DoesNotContain("Alt+Break", window.StatusBarText.Text);

					second.Dispose();
					Assert.StartsWith("usp_x 실행 중…", window.StatusBarText.Text);

					first.Dispose();
					first.Dispose();
					Assert.StartsWith("usp_x 실행 · ", window.StatusBarText.Text);
					Assert.EndsWith("초", window.StatusBarText.Text);
					Assert.NotEqual(running, ((SolidColorBrush)window.StatusBarBorder.Background).Color);

					// 다른 스레드에서 불러도 예외 없이 아무것도 하지 않는다.
					Task.Run(() => Common.BeginActivity("background").Dispose()).Wait();
					Assert.StartsWith("usp_x 실행 · ", window.StatusBarText.Text);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void SelectNode_BringsVirtualizedItemIntoView()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_sel", ("db", "Procedure", 3000));
					var title = server.Children[0].Children.Single(x => x.Name == "Procedure");
					title.IsExpanded = false;
					WpfApp.DoEvents();
					var target = title.Children[2500];

					window.SelectNode(target);
					WpfApp.DoEvents();

					Assert.True(title.IsExpanded);
					Assert.True(target.IsSelected);
					Assert.Same(target, window.DatabaseTreeView.SelectedItem);
					Assert.NotNull(TestWindows.FindItem(window.DatabaseTreeView, target));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void SelectionChange_TracksCurrentDatabase()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_cur", ("db1", "Table", 1), ("db2", "Table", 1));
					WpfApp.DoEvents();

					// 예전에는 DB 노드를 직접 눌러야만 Quick Open 대상 DB가 정해졌다.
					window.SelectNode(server.Children[1].Children[0].Children[0]);
					WpfApp.DoEvents();

					Assert.Same(server.Children[1], window.CurrentDatabaseNode);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void ShowOrFocusPane_ReshowsHiddenPaneWithoutDuplicating()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					LayoutAnchorable Find() => window.MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>()
						.Concat(window.MainDockingManager.Layout.Hidden)
						.Distinct()
						.Single(x => x.Title == "Object Explorer");

					// 숨기지 않은 상태에서 메뉴를 눌러도 새 빈 패널을 만들지 않는다.
					window.ShowOrFocusPane("Object Explorer");
					var pane = Find();
					Assert.False(pane.IsHidden);

					pane.Hide();
					WpfApp.DoEvents();
					Assert.True(pane.IsHidden);

					window.ShowOrFocusPane("Object Explorer");
					WpfApp.DoEvents();
					Assert.False(Find().IsHidden);

					window.ShowOrFocusPane("Unknown Pane");
					Assert.Equal(2, window.MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>().Count());
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void ContextMenu_HoldsNodeNotContainer()
		{
			WpfApp.Run(() =>
			{
				var node = new TreeNode("p", TreeNodeType.ProcedureNode, "srv/db/Procedure/p");

				var menu = TreeViewContextMenu.BuildContextMenu(node, (_, _) => { })!;

				Assert.Same(node, menu.Tag);
				Assert.Equal(TreeViewContextMenu.GetMenuItems(node).Select(x => x.Header), menu.Items.OfType<MenuItem>().Select(x => x.Header));
				Assert.Null(TreeViewContextMenu.BuildContextMenu(new TreeNode("x", TreeNodeType.None, "x"), (_, _) => { }));
			});
		}

		[Fact]
		public void QuickOpenShortcut_IgnoredWhileTyping()
		{
			WpfApp.Run(() =>
			{
				Assert.True(MainWindow.ShouldOpenQuickOpen(Key.OemTilde, ModifierKeys.None, null));
				Assert.True(MainWindow.ShouldOpenQuickOpen(Key.OemTilde, ModifierKeys.None, new TreeView()));
				Assert.False(MainWindow.ShouldOpenQuickOpen(Key.OemTilde, ModifierKeys.None, new TextBox()));
				Assert.False(MainWindow.ShouldOpenQuickOpen(Key.OemTilde, ModifierKeys.Control, null));
				Assert.False(MainWindow.ShouldOpenQuickOpen(Key.A, ModifierKeys.None, null));
			});
		}

		[Fact]
		public void Automation_ReportsUnloadedLazyNodesAsExpandable()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var server = TestWindows.AddServer("srv_a", ("db", "Table", 1));
					var database = server.Children[0];
					var unloaded = database.Children.Single(x => x.Name == "View");
					var loadedTable = database.Children.Single(x => x.Name == "Table");
					WpfApp.DoEvents();

					System.Windows.Automation.ExpandCollapseState State(TreeNode node)
					{
						var item = TestWindows.FindItem(window.DatabaseTreeView, node)!;
						var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(item);
						return ((System.Windows.Automation.Provider.IExpandCollapseProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.ExpandCollapse)).ExpandCollapseState;
					}

					// 예전에는 읽기 전 목록이 잎(LeafNode)으로 보고되어 화면 낭독기로 펼 수 없었다.
					Assert.Equal(System.Windows.Automation.ExpandCollapseState.Collapsed, State(unloaded));
					Assert.Equal(System.Windows.Automation.ExpandCollapseState.Expanded, State(loadedTable));
					Assert.Equal(System.Windows.Automation.ExpandCollapseState.LeafNode, State(loadedTable.Children[0]));

					unloaded.IsLoaded = true;
					WpfApp.DoEvents();
					Assert.Equal(System.Windows.Automation.ExpandCollapseState.LeafNode, State(unloaded));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void ArrowKeys_ExpandUnloadedLazyNodes()
		{
			var unloaded = new TreeNode("Procedure", TreeNodeType.ProcedureTitleNode, "srv/db/Procedure");
			var loaded = new TreeNode("Table", TreeNodeType.TableTitleNode, "srv/db/Table") { IsLoaded = true };
			var table = new TreeNode("t", TreeNodeType.TableNode, "srv/db/Table/t");

			Assert.True(MainWindow.ShouldExpandLazyNodeOnKey(Key.Right, ModifierKeys.None, unloaded));
			Assert.True(MainWindow.ShouldExpandLazyNodeOnKey(Key.Add, ModifierKeys.None, unloaded));
			Assert.True(MainWindow.ShouldExpandLazyNodeOnKey(Key.Multiply, ModifierKeys.None, unloaded));
			// 이미 읽은 노드나 개체 노드는 WPF 기본 동작에 맡긴다.
			Assert.False(MainWindow.ShouldExpandLazyNodeOnKey(Key.Right, ModifierKeys.None, loaded));
			Assert.False(MainWindow.ShouldExpandLazyNodeOnKey(Key.Right, ModifierKeys.None, table));
			Assert.False(MainWindow.ShouldExpandLazyNodeOnKey(Key.Right, ModifierKeys.Shift, unloaded));
			Assert.False(MainWindow.ShouldExpandLazyNodeOnKey(Key.Left, ModifierKeys.None, unloaded));
		}

		[Fact]
		public void ResultPanel_ReplacesStaleResults()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					DataTable Table(string column)
					{
						var table = new DataTable();
						table.Columns.Add(column);
						table.Rows.Add("v");
						return table;
					}

					IReadOnlyList<string?> Ids() => window.StatusPanel.Children.OfType<LayoutAnchorable>().Select(x => x.ContentId).ToList();

					ResultPanelManager.ShowResults(window.StatusPanel, new MultipleQueryResult { Tables = [Table("a"), Table("b"), Table("c")], Messages = ["m"] });
					Assert.Equal(["LOG", "RESULT_0", "RESULT_1", "RESULT_2", "MSG"], Ids());
					Assert.Equal("RESULT_2", window.StatusPanel.SelectedContent?.ContentId);

					// 예전에는 결과가 줄어도 Result 2, 3 탭이 옛 데이터를 담은 채 남았다.
					ResultPanelManager.ShowResults(window.StatusPanel, new MultipleQueryResult { Tables = [Table("x")] });
					Assert.Equal(["LOG", "RESULT_0"], Ids());

					ResultPanelManager.ShowResults(window.StatusPanel, new MultipleQueryResult { Messages = ["only message"] });
					Assert.Equal(["LOG", "MSG"], Ids());
					Assert.Equal("MSG", window.StatusPanel.SelectedContent?.ContentId);

					// 사용자가 닫아(숨겨) 둔 결과 탭도 정리한다.
					window.StatusPanel.Children.OfType<LayoutAnchorable>().Single(x => x.ContentId == "MSG").Hide();
					ResultPanelManager.ClearResults(window.StatusPanel);
					Assert.DoesNotContain(window.MainDockingManager.Layout.Hidden, x => x.ContentId == "MSG");

					// 없는 탭을 고르려 해도 선택이 비지 않는다.
					Common.SetStatusPanelSelectedIndex("NOPE");
					Assert.NotNull(window.StatusPanel.SelectedContent);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void Log_IsCappedAndThreadSafe()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					for (int i = 0; i < Common.MaxLogParagraphs + 50; i++)
					{
						Common.Log($"line {i}");
					}

					Assert.Equal(Common.MaxLogParagraphs, window.StatusTextBlock.Document.Blocks.Count);

					Task.Run(() => Common.Log("from background", LogType.Warning)).Wait();
					Assert.True(WpfApp.WaitUntil(() => new System.Windows.Documents.TextRange(window.StatusTextBlock.Document.ContentStart, window.StatusTextBlock.Document.ContentEnd).Text.Contains("from background")));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}
}
