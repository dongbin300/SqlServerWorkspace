using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views;

using System.IO;
using System.Windows;
using System.Windows.Input;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// Quick Open / External Explorer를 실제 DB로 확인한다(모달이 아닌 창으로 띄워 조작).
	/// </summary>
	public class ToolWindowTests
	{
		[SqlFact]
		public async Task QuickOpen_ListsCurrentServerAndDatabaseOnly()
		{
			using var dev = new TempDatabase("CREATE TABLE dbo.only_dev (id INT)\nGO\nCREATE PROCEDURE dbo.usp_dev AS SELECT 1");
			using var prod = new TempDatabase("CREATE TABLE dbo.only_prod (id INT)");
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					// 같은 서버를 두 연결로 등록한다(예전 캐시는 DB 이름만으로 구분해 연결이 섞였다).
					var first = TestSql.CreateManager();
					first.Database = $"{dev.Name},{prod.Name}";
					var second = TestSql.CreateManager();
					second.Database = dev.Name;
					foreach (var connection in new[] { first, second })
					{
						ResourceManager.Connections.Add(connection);
						ResourceManager.RegisterConnection(connection);
					}

					var devNode = ResourceManager.FindNode(TreePath.ForDatabase(first.Id, dev.Name))!;
					var view = new QuickOpenView { CurrentDatabaseNode = devNode, Left = -20000, Top = -20000, ShowInTaskbar = false };
					view.Show();
					await view.LoadNodesAsync();

					var nodes = view.ItemListBox.ItemsSource.Cast<TreeNode>().ToList();
					Assert.Equal(["only_dev", "usp_dev"], nodes.Select(x => x.Name).OrderBy(x => x));
					Assert.All(nodes, x => Assert.Equal(first.Id, x.ConnectionId));
					Assert.All(nodes, x => Assert.Equal(dev.Name, x.GetDatabaseName()));

					view.FilterTextBox.Text = "usp";
					Assert.Equal(["usp_dev"], view.ItemListBox.ItemsSource.Cast<TreeNode>().Select(x => x.Name));
					view.Close();

					// 선택한 노드로 탭을 열면 그 연결/DB로 열린다.
					var tableNode = nodes.Single(x => x.Name == "only_dev");
					var document = await window.EntryDocumentPane.OpenTabAsync(tableNode);
					Assert.Equal(TabManager.GetTabKey(first.Id, dev.Name, TreeNodeType.TableNode, "only_dev"), document!.ContentId);

					// DB를 고르지 않았으면 빈 목록과 안내.
					var empty = new QuickOpenView { Left = -20000, Top = -20000, ShowInTaskbar = false };
					empty.Show();
					await empty.LoadNodesAsync();
					Assert.Contains("데이터베이스를 먼저 선택", empty.Title);
					empty.Close();
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[Fact]
		public async Task QuickOpen_HugeDatabase_ShowsTheFirstResultsAndFiltersBeforeKeys()
		{
			var connection = new SqlManager(AuthenticationType.WindowsAuthentication, "srv") { Id = $"qo_{Guid.NewGuid():N}", Database = "big" };
			Cache.Loader = x => x.Id == connection.Id
				? new ObjectNames { Tables = ["TB_X"], Procedures = [.. Enumerable.Range(0, 6000).Select(i => $"USP_{i:0000}")] }
				: Cache.DefaultLoader(x);
			try
			{
				await WpfApp.RunAsync(async () =>
				{
					ResourceManager.Connections.Add(connection);
					var view = new QuickOpenView
					{
						CurrentDatabaseNode = TreeViewManager.CreateDatabaseNode(connection.Id, "big"),
						Left = -20000,
						Top = -20000,
						ShowInTaskbar = false,
						ShowActivated = false
					};
					view.Show();
					try
					{
						await view.LoadNodesAsync();

						// 예전에는 개체 수만 개를 전부 목록에 넣어, 글자를 칠 때마다 입력이 끊겼다.
						Assert.Equal(QuickOpenView.MaxResults, view.ItemListBox.Items.Count);
						Assert.Contains($"전체 {6001:N0}개", view.CountTextBlock.Text);

						// 개체가 많으면 입력이 잠시 멈춘 뒤에 거른다.
						view.FilterTextBox.Text = "USP_5999";
						Assert.Equal("TB_X", ((TreeNode)view.ItemListBox.SelectedItem).Name);

						// 그 전에 ↓(또는 Enter)를 누르면 지금 입력으로 먼저 거른다. 안 그러면 직전 목록의 첫 항목이 열렸다.
						var down = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view)!, Environment.TickCount, Key.Down)
						{
							RoutedEvent = Keyboard.PreviewKeyDownEvent
						};
						view.FilterTextBox.RaiseEvent(down);

						Assert.Equal(["USP_5999"], view.ItemListBox.Items.Cast<TreeNode>().Select(x => x.Name));
						Assert.Equal("USP_5999", ((TreeNode)view.ItemListBox.SelectedItem).Name);
						Assert.Equal($"1개 · 전체 {6001:N0}개", view.CountTextBlock.Text);
					}
					finally
					{
						view.Close();
						ResourceManager.Connections.Remove(connection);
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
		public async Task ExternalExplorer_UsesSelectedServerAndDatabase()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.users (id INT)\nGO\nCREATE PROCEDURE dbo.usp_from_file AS SELECT * FROM dbo.users JOIN [dbo].[missing] m ON 1=1");
			var folder = Path.Combine(TestEnvironment.DataDirectory, $"external-{Guid.NewGuid():N}");
			Directory.CreateDirectory(Path.Combine(folder, "sub"));
			File.WriteAllText(Path.Combine(folder, "sub", "Service.cs"), "call(\"usp_from_file\"); other(\"usp_unknown\");");

			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = TestSql.CreateManager(db.Name);
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);

					var view = new ExternalExplorerView { EntryDocumentPane = window.EntryDocumentPane, Left = -20000, Top = -20000, ShowInTaskbar = false };
					view.Show();
					WpfApp.DoEvents();

					Assert.Equal(connection.DisplayName, view.ServerComboBox.SelectedItem!.ToString());
					Assert.Equal(db.Name, view.DatabaseComboBox.SelectedItem);

					// 없는 폴더는 예외 대신 경고만 남긴다.
					view.SearchDirectoryTextBox.Text = Path.Combine(folder, "nope");
					view.SearchButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					Assert.Null(view.FileListBox.ItemsSource);

					view.SearchDirectoryTextBox.Text = folder;
					view.SearchFilePatternTextBox.Text = "*.cs";
					view.SearchProcedurePatternTextBox.Text = "usp_*";
					view.SearchButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
					Assert.Equal([Path.Combine("sub", "Service.cs")], view.FileListBox.ItemsSource!.Cast<string>());

					view.FileListBox.SelectedIndex = 0;
					Assert.Equal(["usp_from_file", "usp_unknown"], view.ProcedureListBox.ItemsSource!.Cast<string>().OrderBy(x => x));

					view.ProcedureListBox.SelectedItem = "usp_from_file";
					Assert.True(WpfApp.WaitUntil(() => view.TableListBox.ItemsSource != null, 10000));
					Assert.Equal(["missing", "users"], view.TableListBox.ItemsSource!.Cast<string>().OrderBy(x => x));

					view.Close();
					await Task.CompletedTask;
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}
}
