using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views;
using SqlServerWorkspace.Views.Controls;

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 화면을 PNG로 남겨 눈으로 확인할 때 쓴다. 환경 변수 SSW_SNAPSHOT_DIR(저장 폴더)과 SSW_TEST_SQL이 있을 때만 돈다.
	/// 원격 데스크톱이 최소화되어 화면 캡처가 안 될 때도 RenderTargetBitmap은 그려진다(WebView2 영역은 비어 보인다).
	/// </summary>
	public class SnapshotTests
	{
		private static readonly string? SnapshotDirectory = Environment.GetEnvironmentVariable("SSW_SNAPSHOT_DIR");

		private const string Script = """
			CREATE SCHEMA sales
			GO
			CREATE TABLE dbo.[order] (id INT PRIMARY KEY, amount DECIMAL(10,2), note NVARCHAR(100))
			GO
			INSERT dbo.[order] VALUES (1, 10.50, N'C:\temp\new'), (2, 20, N'한글'), (3, NULL, N''), (4, 1234567.89, NULL)
			GO
			CREATE VIEW dbo.v_orders AS SELECT * FROM dbo.[order]
			GO
			CREATE FUNCTION dbo.fn_tax(@v DECIMAL(10,2)) RETURNS DECIMAL(10,2) AS BEGIN RETURN @v * 0.1 END
			GO
			CREATE PROCEDURE dbo.usp_child AS SELECT 1
			GO
			CREATE PROCEDURE dbo.usp_main AS
			-- 주석 속 참조는 무시: SELECT * FROM sales.orders
			SELECT o.*, dbo.fn_tax(o.amount) FROM dbo.[order] o
			SELECT * FROM dbo.v_orders
			EXEC dbo.usp_child
			GO
			CREATE PROCEDURE sales.usp_report AS SELECT 1
			GO
			DECLARE @i INT = 0, @sql NVARCHAR(MAX)
			WHILE @i < 300
			BEGIN
				SET @sql = N'CREATE PROCEDURE dbo.usp_bulk_' + RIGHT('000' + CAST(@i AS NVARCHAR(10)), 3) + N' AS SELECT 1'
				EXEC (@sql)
				SET @i += 1
			END
			""";

		private static void Save(FrameworkElement element, string name)
		{
			element.UpdateLayout();
			var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
			bitmap.Render(element);
			var encoder = new PngBitmapEncoder();
			encoder.Frames.Add(BitmapFrame.Create(bitmap));
			using var stream = File.Create(Path.Combine(SnapshotDirectory!, name));
			encoder.Save(stream);
		}

		[Fact]
		public async Task Snapshot_ObjectExplorerAndTableTab()
		{
			if (string.IsNullOrEmpty(SnapshotDirectory) || !TestSql.IsAvailable)
			{
				return;
			}

			Directory.CreateDirectory(SnapshotDirectory);
			using var db = new TempDatabase(Script);

			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = TestSql.CreateManager(db.Name);
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);

					var database = ResourceManager.FindNode(TreePath.ForDatabase(connection.Id, db.Name))!;
					database.IsExpanded = true;
					var procedures = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.ProcedureNode)!;
					await TreeViewManager.ExpandAsync(procedures);
					var tables = TreeViewManager.FindTitleNode(connection.Id, db.Name, TreeNodeType.TableNode)!;
					await TreeViewManager.ExpandAsync(tables);

					var main = procedures.Children.Single(x => x.Name == "usp_main");
					await window.ActivateNodeAsync(main);
					window.SelectNode(main.Children.First());
					WpfApp.DoEvents();
					Save(window, "01-tree.png");

					window.AddKeyword("report;child");
					window.DatabaseTreeViewFilterTextBox.Text = "입력 중인 글자 usp_main";
					WpfApp.DoEvents();
					Save(window, "02-filter.png");
					window.DatabaseTreeViewFilterTextBox.Text = string.Empty;
					window.RemoveKeyword("report");
					window.RemoveKeyword("child");

					var document = await window.EntryDocumentPane.OpenTabAsync(tables.Children.Single(x => x.Name == "order"));
					await ((TableViewControl)document!.Content).InitialLoad.WaitAsync(TimeSpan.FromSeconds(60));
					WpfApp.DoEvents();
					Save(window, "03-table.png");

					var quickOpen = new QuickOpenView { CurrentDatabaseNode = database, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
					quickOpen.Show();
					await quickOpen.LoadNodesAsync();
					quickOpen.FilterTextBox.Text = "usp_b";
					quickOpen.ApplyFilter();
					WpfApp.DoEvents();
					Save(quickOpen, "04-quickopen.png");
					quickOpen.Close();

					// 대화상자들(모달 대신 그냥 띄워서 그린다)
					void SaveWindow(Window dialog, string name)
					{
						dialog.Left = -20000;
						dialog.Top = -20000;
						dialog.ShowInTaskbar = false;
						dialog.ShowActivated = false;
						dialog.Show();
						WpfApp.DoEvents();
						Save(dialog, name);
						dialog.Close();
					}

					SaveWindow(new ConnectionView(connection), "05-connection.png");
					SaveWindow(new NameView { NameText = "usp_main_copy" }, "06-name.png");
					var tableEdit = new TableEditView { Manager = connection.ForDatabase(db.Name), TableName = "order" };
					SaveWindow(tableEdit, "07-table-edit.png");
					SaveWindow(new ExternalExplorerView { EntryDocumentPane = window.EntryDocumentPane }, "08-external-explorer.png");
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}
}
