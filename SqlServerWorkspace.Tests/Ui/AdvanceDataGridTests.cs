using SqlServerWorkspace.Extensions;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views.CustomControls;

using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 편집 그리드의 새 행/붙여넣기/지우기/복사. 실제 창에 띄워 바인딩까지 확인한다.
	/// </summary>
	public class AdvanceDataGridTests
	{
		private static (Window Window, AdvanceDataGrid Grid, DataTable Table) Create(bool editable = true)
		{
			var table = new DataTable();
			table.Columns.Add("id", typeof(int));
			table.Columns.Add("my name", typeof(string));
			table.Columns.Add("amount", typeof(decimal));
			table.Columns.Add("created", typeof(DateTime));
			table.Columns.Add("odd.na]me,x", typeof(string));
			table.Rows.Add(1, "a", 1.5m, new DateTime(2024, 1, 2, 3, 4, 5, 678), "o1");
			table.Rows.Add(2, "b", DBNull.Value, DBNull.Value, "o2");
			table.AcceptChanges();

			var grid = new AdvanceDataGrid
			{
				Style = (Style)Application.Current.Resources[editable ? "DarkDataGrid" : "DarkDataGridSimple"],
				ItemsSource = table.DefaultView,
				SelectionUnit = DataGridSelectionUnit.CellOrRowHeader,
				SelectionMode = DataGridSelectionMode.Extended
			};
			if (editable)
			{
				grid.FillSqlDataTable(table, null);
				foreach (var column in grid.Columns.Take(4))
				{
					column.IsReadOnly = false;
				}
				grid.Columns[0].IsReadOnly = true; // id: 서버가 정하는 컬럼처럼
			}
			else
			{
				grid.FillSqlDataTableSimple(table);
			}

			var window = new Window { Content = grid, Width = 900, Height = 400, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
			window.Show();
			WpfApp.DoEvents();
			return (window, grid, table);
		}

		private static void SelectCell(AdvanceDataGrid grid, int row, int column)
		{
			grid.SelectedCells.Clear();
			var cell = new DataGridCellInfo(grid.Items[row], grid.Columns[column]);
			grid.CurrentCell = cell;
			grid.SelectedCells.Add(cell);
		}

		[Fact]
		public void BoundColumnName_ResolvesBracketAndDottedNames()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					Assert.Equal("my name", AdvanceDataGrid.GetBoundColumnName(grid.Columns[1], table));
					// 특이한 이름은 순서로 묶이지만 정렬 경로(SortMemberPath)로 원래 이름을 찾는다.
					Assert.Equal("odd.na]me,x", AdvanceDataGrid.GetBoundColumnName(grid.Columns[4], table));
					Assert.True(grid.Columns[4].IsReadOnly);
					Assert.False(grid.Columns[4].CanUserSort);
					Assert.Contains(TestWindows.Descendants<TextBlock>(grid), x => x.Text == "o1");

					var simple = new DataGridTextColumn { Binding = new Binding("[amount]") };
					Assert.Equal("amount", AdvanceDataGrid.GetBoundColumnName(simple, table));
					Assert.Null(AdvanceDataGrid.GetBoundColumnName(new DataGridTextColumn { Binding = new Binding("nope") }, table));
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void NewRowThroughGrid_AddsExactlyOneRowWithValue()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					grid.CurrentCell = new DataGridCellInfo(CollectionView.NewItemPlaceholder, grid.Columns[1]);
					Assert.True(grid.BeginEdit());
					WpfApp.DoEvents();

					var editor = TestWindows.Descendants<TextBox>(grid).Single();
					editor.Text = "새 행";
					Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
					WpfApp.DoEvents();

					var added = table.Rows.Cast<DataRow>().Where(x => x.RowState == DataRowState.Added).ToList();
					Assert.Single(added);
					Assert.Equal("새 행", added[0]["my name"]);
					Assert.Equal(DBNull.Value, added[0]["amount"]);
					Assert.Equal(3, table.Rows.Count);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void Paste_TabsAndLines_SkipsReadOnlyAndEmptyBecomesNull()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					SelectCell(grid, 0, 0);

					// id 컬럼은 읽기 전용이라 건너뛴다. 빈 칸은 NULL로 들어간다. 예전에는 빈 값에서 예외가 나 붙여넣기가 멈췄다.
					grid.PasteText("99\tx\t\t2025-05-06\r\n98\ty\t3.25\t\r\n97\tz\t1\t2020-01-01\r\n");

					Assert.Equal([1, 2, DBNull.Value], table.Rows.Cast<DataRow>().Select(x => x["id"]));
					Assert.Equal(["x", "y", "z"], table.Rows.Cast<DataRow>().Select(x => x["my name"]));
					Assert.Equal(DBNull.Value, table.Rows[0]["amount"]);
					Assert.Equal(3.25m, table.Rows[1]["amount"]);
					Assert.Equal(new DateTime(2025, 5, 6), table.Rows[0]["created"]);
					Assert.Equal(DBNull.Value, table.Rows[1]["created"]);
					Assert.Equal(DataRowState.Added, table.Rows[2].RowState);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void Paste_IntoSortedGrid_WritesToTheRowsThatWereSelected()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					// 예전에는 화면 순서(인덱스)로 행을 찾아, 정렬된 그리드에서 새 행이 위로 정렬되면 엉뚱한 기존 행을 덮어썼다.
					table.DefaultView.Sort = "[my name] ASC";
					WpfApp.DoEvents();
					SelectCell(grid, 1, 1);
					Assert.Equal("b", ((DataRowView)grid.Items[1])["my name"]);

					grid.PasteText("z1\r\nz2\r\nz3\r\n");

					var rows = table.Rows.Cast<DataRow>().ToList();
					Assert.Equal(["a", "z1", "z2", "z3"], rows.Select(x => x["my name"]));
					Assert.Equal(DataRowState.Unchanged, rows[0].RowState);
					Assert.Equal(DataRowState.Modified, rows[1].RowState);
					Assert.All(rows.Skip(2), x => Assert.Equal(DataRowState.Added, x.RowState));
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void Paste_WithBadValue_ChangesNothing()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					// 예전에는 잘못된 값이 나오기 전까지만 들어가고 빈 새 행이 남았다.
					var alerts = new List<string>();
					UserPrompt.Alert = alerts.Add;

					SelectCell(grid, 1, 1);
					grid.PasteText("x\t1\r\ny\tnot-a-number\r\nz\t3");

					Assert.Contains("not-a-number", Assert.Single(alerts));
					Assert.Equal(2, table.Rows.Count);
					Assert.Equal(["a", "b"], table.Rows.Cast<DataRow>().Select(x => x["my name"]));
				}
				finally
				{
					UserPrompt.Reset();
					window.Close();
				}
			});
		}

		[Fact]
		public void Paste_IntoReadOnlyColumn_DoesNotAddEmptyRows()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					// 읽기 전용(Identity 같은) 컬럼에만 붙여넣으면 쓸 값이 없다. 예전에는 줄 수만큼 빈 새 행이 생겨 저장하면 DEFAULT VALUES로 들어갔다.
					SelectCell(grid, 1, 0);
					grid.PasteText("7\r\n8\r\n9");

					Assert.Equal(2, table.Rows.Count);
					Assert.All(table.Rows.Cast<DataRow>(), x => Assert.Equal(DataRowState.Unchanged, x.RowState));

					// 쓸 값이 있는 줄만 새 행이 된다(둘째 줄은 id만 있어 건너뛴다).
					grid.PasteText("1\tx\r\n2\r\n3\ty");
					Assert.Equal(["a", "x", "y"], table.Rows.Cast<DataRow>().Select(x => x["my name"]));
					Assert.Equal(DataRowState.Added, table.Rows[2].RowState);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void DateCell_KeepsFractionalSecondsWhenEdited()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					// 예전에는 초까지만 보여 줘서 셀을 편집하면(다른 부분만 고쳐도) 밀리초가 0으로 바뀌어 저장됐다.
					Assert.Contains(TestWindows.Descendants<TextBlock>(grid), x => x.Text == "2024-01-02 03:04:05.678");

					grid.CurrentCell = new DataGridCellInfo(grid.Items[0], grid.Columns[3]);
					Assert.True(grid.BeginEdit());
					WpfApp.DoEvents();
					var editor = TestWindows.Descendants<TextBox>(grid).Single();
					Assert.Equal("2024-01-02 03:04:05.678", editor.Text);

					editor.Text = "2024-01-03 03:04:05.678";
					Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));

					Assert.Equal(new DateTime(2024, 1, 3, 3, 4, 5, 678), table.Rows[0]["created"]);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void DeleteKey_ClearsSelectedWritableCells()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					grid.SelectedCells.Clear();
					grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[0], grid.Columns[0]));
					grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[0], grid.Columns[1]));

					typeof(AdvanceDataGrid).GetMethod("DeleteSelectedCells", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(grid, null);

					Assert.Equal(1, table.Rows[0]["id"]);
					Assert.Equal(DBNull.Value, table.Rows[0]["my name"]);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void Copy_UsesSourceValuesInDisplayOrder()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, _) = Create();
				try
				{
					grid.SelectedCells.Clear();
					grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[1], grid.Columns[1]));
					grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[0], grid.Columns[3]));
					grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[0], grid.Columns[1]));

					Assert.Equal("a\t2024-01-02 03:04:05.678\r\nb", grid.BuildSelectedCellsText());
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void CopyAll_FollowsSortAndSkipsDeletedRows()
		{
			WpfApp.Run(() =>
			{
				var (window, _, table) = Create(editable: false);
				try
				{
					table.Rows.Add(3, "c", 2m, DBNull.Value, "o3");
					table.Rows[0].Delete();
					table.DefaultView.Sort = "id DESC";

					var text = AdvanceDataGrid.BuildAllDataText(table.DefaultView);

					Assert.Equal("id\tmy name\tamount\tcreated\todd.na]me,x\r\n3\tc\t2\t\to3\r\n2\tb\t\t\to2", text);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void DuplicateAndDeleteRows_UseTargetRowInCellSelectionMode()
		{
			WpfApp.Run(() =>
			{
				var (window, grid, table) = Create();
				try
				{
					// 셀만 선택한 상태(SelectedItem 없음)에서도 메뉴 동작이 대상 행을 찾는다.
					SelectCell(grid, 0, 1);
					Assert.Null(grid.SelectedItem);

					grid.DuplicateRow();
					Assert.Equal(3, table.Rows.Count);
					Assert.Equal("a", table.Rows[1]["my name"]);
					Assert.Equal(DataRowState.Added, table.Rows[1].RowState);

					SelectCell(grid, 2, 1);
					grid.DeleteRows();
					Assert.Equal(DataRowState.Deleted, table.Rows[2].RowState);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void ResultGrid_ShowsOddColumnNames()
		{
			WpfApp.Run(() =>
			{
				// 예전에는 이름에 ]나 ,가 들어간 컬럼이 하나만 있어도 결과 그리드를 만들다 예외가 나 결과 전체가 안 보였다.
				var table = new DataTable();
				table.Columns.Add("a]b,c");
				table.Columns.Add("x.y");
				table.Columns.Add("(no name)");
				table.Rows.Add("1", "2", "3");

				var grid = ResultPanelManager.CreateDataGridWithRowCount(table);
				var window = new Window { Content = grid, Width = 600, Height = 300, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
				window.Show();
				WpfApp.DoEvents();
				try
				{
					var texts = TestWindows.Descendants<TextBlock>(grid).Select(x => x.Text).ToList();
					Assert.Contains("1", texts);
					Assert.Contains("2", texts);
					Assert.Contains("3", texts);
					Assert.Contains("총 1건", texts);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void Cells_ShowNullBinaryAndAlignNumbers()
		{
			WpfApp.Run(() =>
			{
				var table = new DataTable();
				table.Columns.Add("text", typeof(string));
				table.Columns.Add("bin", typeof(byte[]));
				table.Columns.Add("num", typeof(int));
				table.Rows.Add(string.Empty, new byte[] { 1, 2, 255 }, 5);
				table.Rows.Add(DBNull.Value, new byte[100], DBNull.Value);
				table.AcceptChanges();

				var grid = new AdvanceDataGrid { Style = (Style)Application.Current.Resources["DarkDataGrid"], ItemsSource = table.DefaultView };
				grid.FillSqlDataTable(table, null);
				grid.Columns[0].IsReadOnly = false;
				var window = new Window { Content = grid, Width = 900, Height = 300, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
				window.Show();
				WpfApp.DoEvents();
				try
				{
					TextBlock Cell(int row, int column) => (TextBlock)grid.Columns[column].GetCellContent(grid.Items[row]);

					var nullBrush = (System.Windows.Media.SolidColorBrush)Application.Current.Resources["NullForeground"];

					// 예전에는 NULL과 빈 문자열이 똑같이 빈 칸이었다. NULL은 흐린 기울임꼴 NULL로 보인다.
					Assert.Equal(string.Empty, Cell(0, 0).Text);
					Assert.Equal(FontStyles.Normal, Cell(0, 0).FontStyle);
					Assert.Equal("NULL", Cell(1, 0).Text);
					Assert.Equal(FontStyles.Italic, Cell(1, 0).FontStyle);
					Assert.Equal(nullBrush.Color, ((System.Windows.Media.SolidColorBrush)Cell(1, 0).Foreground).Color);

					// 바이너리는 System.Byte[] 대신 16진수(긴 값은 앞부분만).
					Assert.Equal("0x0102FF", Cell(0, 1).Text);
					Assert.EndsWith("…", Cell(1, 1).Text);

					// 숫자는 오른쪽, 글자는 왼쪽 정렬.
					Assert.Equal(HorizontalAlignment.Right, Cell(0, 2).HorizontalAlignment);
					Assert.Equal(HorizontalAlignment.Left, Cell(0, 0).HorizontalAlignment);
					Assert.Equal("NULL", Cell(1, 2).Text);

					// 편집할 때는 NULL이 빈 칸이다("NULL"이라는 글자가 값으로 들어가지 않는다).
					grid.CurrentCell = new DataGridCellInfo(grid.Items[1], grid.Columns[0]);
					Assert.True(grid.BeginEdit());
					WpfApp.DoEvents();
					Assert.Equal(string.Empty, TestWindows.Descendants<TextBox>(grid).Single().Text);
					grid.CancelEdit();
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void LargeGrid_VirtualizesColumnsAndRows()
		{
			WpfApp.Run(() =>
			{
				var table = new DataTable();
				for (int i = 0; i < 200; i++)
				{
					table.Columns.Add($"c{i}", typeof(int));
				}
				for (int r = 0; r < 2000; r++)
				{
					table.Rows.Add(Enumerable.Range(0, 200).Select(i => (object)(r + i)).ToArray());
				}

				var grid = ResultPanelManager.CreateDataGridWithRowCount(table);
				var window = new Window { Content = grid, Width = 900, Height = 400, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
				window.Show();
				WpfApp.DoEvents();
				try
				{
					// 예전에는 컬럼 가상화가 꺼져 있어 화면 밖 컬럼까지 행마다 셀을 모두 만들었다(300컬럼이면 한 페이지 스크롤에 수천 개).
					var cells = TestWindows.Descendants<DataGridCell>(grid).Count();
					Assert.InRange(cells, 1, 1500);
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void FormattedValues()
		{
			Assert.Equal(string.Empty, AdvanceDataGrid.GetFormattedValue(DBNull.Value));
			Assert.Equal(string.Empty, AdvanceDataGrid.GetFormattedValue(null));
			Assert.Equal("2024-01-02 03:04:05", AdvanceDataGrid.GetFormattedValue(new DateTime(2024, 1, 2, 3, 4, 5)));
			Assert.Equal("2024-01-02 03:04:05.007", AdvanceDataGrid.GetFormattedValue(new DateTime(2024, 1, 2, 3, 4, 5, 7)));
			// datetime2(7)의 밀리초 아래 자리도 잃지 않는다.
			Assert.Equal("2024-01-02 03:04:05.1234567", AdvanceDataGrid.GetFormattedValue(new DateTime(2024, 1, 2, 3, 4, 5).AddTicks(1234567)));
			Assert.Equal("2024-01-02 03:04:05.5 +09:00", AdvanceDataGrid.GetFormattedValue(new DateTimeOffset(2024, 1, 2, 3, 4, 5, 500, TimeSpan.FromHours(9))));
			Assert.Equal("0x0102FF", AdvanceDataGrid.GetFormattedValue(new byte[] { 1, 2, 255 }));
		}
	}
}
