using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

using System.Data;
using System.Windows.Controls;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 사용자가 탭/패널을 끌어 레이아웃을 바꾼 뒤에도 탭과 결과가 화면에 나오는지.
	/// AvalonDock은 비어 있는 창을 레이아웃에서 떼어 내므로(CollectGarbage), XAML의 이름 붙은 창(EntryDocumentPane, StatusPanel)이 사라질 수 있다.
	/// </summary>
	public class LayoutTests
	{
		/// <summary>
		/// 문서 창을 오른쪽으로 나눈 뒤 처음 창의 탭을 모두 새 창으로 옮긴다(DocumentPaneDropTarget과 같은 순서).
		/// </summary>
		private static LayoutDocumentPane SplitAndEmptyDocumentPane(MainWindow window)
		{
			var pane = window.EntryDocumentPane;
			var parent = (LayoutPanel)pane.Parent;
			var group = new LayoutDocumentPaneGroup { Orientation = Orientation.Horizontal };
			parent.ReplaceChildAt(parent.IndexOfChild(pane), group);
			group.Children.Add(pane);

			var newPane = new LayoutDocumentPane();
			group.Children.Add(newPane);
			foreach (var document in pane.Children.ToList())
			{
				pane.Children.Remove(document);
				newPane.Children.Add(document);
			}

			window.MainDockingManager.Layout.CollectGarbage();
			WpfApp.DoEvents();
			return newPane;
		}

		private static MultipleQueryResult OneResult()
		{
			var table = new DataTable();
			table.Columns.Add("a");
			table.Rows.Add("1");
			return new MultipleQueryResult { Tables = [table], Messages = ["done"] };
		}

		[Fact]
		public void SplitDocumentPane_TabsStillFoundAndNewTabsGoToALivePane()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					window.EntryDocumentPane.Children.Clear();
					window.EntryDocumentPane.Children.Add(new LayoutDocument { Title = "a", ContentId = "conn/db/Procedure/a" });
					window.EntryDocumentPane.Children.Add(new LayoutDocument { Title = "b", ContentId = "conn/db/Procedure/b" });

					var newPane = SplitAndEmptyDocumentPane(window);

					// 예전에는 떼어 낸 EntryDocumentPane에 탭을 계속 넣어서 새로 연 탭이 보이지 않았다.
					Assert.Null(window.EntryDocumentPane.Root);
					Assert.Same(newPane, window.DocumentPane);
					Assert.NotNull(window.DocumentPane.FindTab("conn/db/Procedure/a"));
					Assert.Equal(2, window.DocumentPane.GetConnectionTabs("conn").Count);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void MovedLogPanel_ResultsStillShow()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					// 로그 패널을 왼쪽 창으로 옮기면 아래 창(StatusPanel)이 비어 떨어져 나간다.
					var log = window.StatusPanel.Children.OfType<LayoutAnchorable>().Single(x => x.ContentId == ResultPanelManager.LogContentId);
					window.StatusPanel.Children.Remove(log);
					window.DatabasePane.Children.Add(log);
					window.MainDockingManager.Layout.CollectGarbage();
					WpfApp.DoEvents();
					Assert.Null(window.StatusPanel.Root);

					// 로그가 남을 때마다 로그 탭으로 바뀌어 트리가 가려지지 않는다.
					var explorer = window.DatabasePane.Children.Single(x => x.ContentId == "OBJECT_EXPLORER");
					explorer.IsSelected = true;
					Common.Log("x");
					Assert.True(explorer.IsSelected);

					// 예전에는 떼어 낸 창에 결과를 넣어 실행 결과가 보이지 않았다. 이제 로그 패널이 있는 창에 넣는다.
					ResultPanelManager.ShowResults(window.ResultPane, OneResult());
					var result = window.MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>().Single(x => x.ContentId == "RESULT_0");
					Assert.Same(window.DatabasePane, result.Parent);

					// 로그 패널마저 띄워 두면 아래 창을 원래 자리에 다시 붙인다. 이전 결과는 지워진다.
					log.Float();
					WpfApp.DoEvents();
					ResultPanelManager.ClearResults(window.DatabasePane);
					window.MainDockingManager.Layout.CollectGarbage();
					ResultPanelManager.ShowResults(window.ResultPane, OneResult());

					Assert.NotNull(window.StatusPanel.Root);
					Assert.Equal(["RESULT_0", "MSG"], window.StatusPanel.Children.Select(x => x.ContentId));
					Assert.Single(window.MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>(), x => x.ContentId == "RESULT_0");

					// 로그를 남겨도 창을 다시 만들지 않는다(찾기만 한다).
					Common.Log("x");
					Assert.Single(window.MainDockingManager.Layout.Descendents().OfType<LayoutAnchorablePane>(), x => ReferenceEquals(x, window.StatusPanel));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public void AutoHiddenResultTabs_AreClearedWithTheRest()
		{
			WpfApp.Run(() =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					ResultPanelManager.ShowResults(window.ResultPane, OneResult());
					var oldResult = window.StatusPanel.Children.OfType<LayoutAnchorable>().Single(x => x.ContentId == "RESULT_0");

					// 결과 탭을 자동 숨김(가장자리 탭)으로 두면 창이 아니라 LayoutAnchorGroup에 들어간다. 예전에는 지우지 못해 같은 ID의 옛 결과가 쌓였다.
					oldResult.ToggleAutoHide();
					WpfApp.DoEvents();
					Assert.IsType<LayoutAnchorGroup>(oldResult.Parent);

					ResultPanelManager.ShowResults(window.ResultPane, OneResult());

					var results = window.MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>().Where(x => x.ContentId == "RESULT_0").ToList();
					Assert.Single(results);
					Assert.NotSame(oldResult, results[0]);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[SqlFact]
		public async Task SplitDocumentPane_OpeningFromTreeShowsTheTab()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY)\nGO\nCREATE TABLE dbo.u (id INT PRIMARY KEY)");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = TestSql.CreateManager(db.Name);
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);
					var title = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.TableNode)!;
					await TreeViewManager.ExpandAsync(title);

					await window.ActivateNodeAsync(title.Children.Single(x => x.Name == "t"));
					SplitAndEmptyDocumentPane(window);

					await window.ActivateNodeAsync(title.Children.Single(x => x.Name == "u"));

					var documents = window.DocumentPane.GetAllDocuments().ToList();
					Assert.Equal(["t", "u"], documents.Select(x => x.Title));
					Assert.All(documents, x => Assert.NotNull(x.Root));
					Assert.Empty(window.EntryDocumentPane.Children);
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}
}
