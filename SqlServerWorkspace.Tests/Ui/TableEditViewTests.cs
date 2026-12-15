using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views;

using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SqlServerWorkspace.Tests.Ui
{
	/// <summary>
	/// 테이블 컬럼 편집 창(Edit)을 실제 DB로 확인한다. 성공 경로만 다룬다(실패 시 MessageBox가 떠 테스트가 멈추므로).
	/// </summary>
	public class TableEditViewTests
	{
		private static void PressSave(TableEditView view, DataRowView row) => PressRowButton(view, row, "Save");

		private static void PressRowButton(TableEditView view, DataRowView row, string content)
		{
			var gridRow = (DataGridRow)view.ColumnDataGrid.ItemContainerGenerator.ContainerFromItem(row);
			var button = TestWindows.Descendants<Button>(gridRow).Single(x => (x.Content as string) == content);
			button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
		}

		/// <summary>
		/// 셀을 그리드 편집으로 고친다(CellEditEnding까지 거친다).
		/// </summary>
		private static void EditCell(TableEditView view, DataRowView row, string header, string text)
		{
			var grid = view.ColumnDataGrid;
			grid.CurrentCell = new DataGridCellInfo(row, grid.Columns.Single(x => (x.Header as string) == header));
			Assert.True(grid.BeginEdit());
			WpfApp.DoEvents();
			TestWindows.Descendants<TextBox>(grid).Single().Text = text;
			Assert.True(grid.CommitEdit(DataGridEditingUnit.Row, true));
			WpfApp.DoEvents();
		}

		private static TableEditView Show(SqlServerWorkspace.Data.SqlManager manager, string tableName)
		{
			var view = new TableEditView { Manager = manager, TableName = tableName, Left = -20000, Top = -20000, ShowInTaskbar = false };
			view.Show();
			WpfApp.DoEvents();
			return view;
		}

		private static List<DataRowView> Rows(TableEditView view) => ((DataView)view.ColumnDataGrid.ItemsSource).Cast<DataRowView>().ToList();

		[SqlFact]
		public void RenamingKeyColumn_KeepsPrimaryKeyAndForeignKeys()
		{
			// 예전에는 이름을 바꾸기 전에 기본키를 읽어, 키 컬럼 이름만 바꿔도 기본키가 바뀐 것으로 보고 외래키 삭제를 묻고 PK를 다시 만들었다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT NOT NULL CONSTRAINT PK_t PRIMARY KEY, v INT NULL)\nGO\nCREATE TABLE dbo.c (id INT PRIMARY KEY, t_id INT CONSTRAINT FK_c_t REFERENCES dbo.t (id))");
			WpfApp.Run(() =>
			{
				var confirms = new List<string>();
				UserPrompt.Confirm = (message, _) => { confirms.Add(message); return false; };
				var view = Show(db.Manager(), "t");
				try
				{
					var rows = Rows(view);
					EditCell(view, rows[0], "Name", "t_id_key");
					PressSave(view, rows[0]);

					Assert.Empty(confirms);
					Assert.Equal("PK_t", db.Scalar("SELECT name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.t') AND type = 'PK'"));
					Assert.Equal(["t_id_key"], db.Manager().GetTablePrimaryKeyNames("t"));
					Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM sys.foreign_keys WHERE name = 'FK_c_t'"));
				}
				finally
				{
					UserPrompt.Reset();
					view.Close();
				}
			});
		}

		[SqlFact]
		public void DeleteColumn_DropsTheColumnByItsServerName()
		{
			// 예전에는 그리드에서 고친(저장 전) 이름으로 지워서, phone2를 phone으로 고쳐 쓴 행을 지우면 실제 phone 컬럼이 지워졌다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, phone VARCHAR(20), phone2 VARCHAR(20))");
			WpfApp.Run(() =>
			{
				UserPrompt.Confirm = (_, _) => true;
				var view = Show(db.Manager(), "t");
				try
				{
					var rows = Rows(view);
					EditCell(view, rows[2], "Name", "phone");
					PressRowButton(view, rows[2], "Delete");

					Assert.Equal(["id", "phone"], db.Manager().GetTableInfo("t").Columns.Select(x => x.Name));
				}
				finally
				{
					UserPrompt.Reset();
					view.Close();
				}
			});
		}

		[SqlFact]
		public void DuplicatedRow_IsANewColumnNotTheOriginal()
		{
			// 그리드의 Duplicate는 숨은 원래 이름(NamePrev)까지 복사했다. 복제한 행을 Phone2로 고쳐 지우면 실제 phone 컬럼이 지워졌다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, phone VARCHAR(20))");
			WpfApp.Run(() =>
			{
				var confirms = new List<string>();
				UserPrompt.Confirm = (message, _) => { confirms.Add(message); return true; };
				var view = Show(db.Manager(), "t");
				try
				{
					var grid = view.ColumnDataGrid;
					grid.SelectedCells.Clear();
					grid.CurrentCell = new DataGridCellInfo(Rows(view)[1], grid.Columns[0]);
					grid.SelectedCells.Add(grid.CurrentCell);
					grid.DuplicateRow();
					WpfApp.DoEvents();

					var copy = Rows(view)[2];
					Assert.Equal("phone", copy["Name"]);
					Assert.Equal(string.Empty, copy["NamePrev"]);

					// 지우면 그리드에서만 지운다(서버에는 아직 없는 새 컬럼).
					PressRowButton(view, copy, "Delete");
					Assert.Empty(confirms);
					Assert.Equal(["id", "phone"], db.Manager().GetTableInfo("t").Columns.Select(x => x.Name));

					// 다시 복제해 이름을 고쳐 저장하면 새 컬럼이 추가되고 원본은 그대로다.
					grid.SelectedCells.Clear();
					grid.CurrentCell = new DataGridCellInfo(Rows(view)[1], grid.Columns[0]);
					grid.SelectedCells.Add(grid.CurrentCell);
					grid.DuplicateRow();
					WpfApp.DoEvents();
					copy = Rows(view)[2];
					EditCell(view, copy, "Name", "phone2");
					PressSave(view, copy);

					Assert.Equal(["id", "phone", "phone2"], db.Manager().GetTableInfo("t").Columns.Select(x => x.Name));
				}
				finally
				{
					UserPrompt.Reset();
					view.Close();
				}
			});
		}

		[SqlFact]
		public void GridEdits_DoNotMoveTheSavedState()
		{
			// 예전에는 편집할 때마다 고치기 전 값을 Prev에 넣어, 설명을 a → b → a로 고치면 바뀐 것이 없다고 보고 저장하지 않았다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v INT NULL)");
			WpfApp.Run(() =>
			{
				var view = Show(db.Manager(), "t");
				try
				{
					var rows = Rows(view);
					EditCell(view, rows[1], "Description", "a");
					EditCell(view, rows[1], "Description", "b");
					EditCell(view, rows[1], "Description", "a");
					Assert.Equal(string.Empty, rows[1]["DescriptionPrev"]);
					PressSave(view, rows[1]);

					Assert.Equal("a", db.Manager().GetTableInfo("t").GetColumn("v").Description);
					Assert.Equal("a", rows[1]["DescriptionPrev"]);
				}
				finally
				{
					view.Close();
				}
			});
		}

		[SqlFact]
		public void ModifyColumnTypeAndPrimaryKey()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT NOT NULL CONSTRAINT PK_t PRIMARY KEY CLUSTERED, v VARCHAR(10) NULL, w INT NULL)");
			WpfApp.Run(() =>
			{
				var view = new TableEditView { Manager = db.Manager(), TableName = "t", Left = -20000, Top = -20000, ShowInTaskbar = false };
				view.Show();
				WpfApp.DoEvents();
				try
				{
					var rows = ((DataView)view.ColumnDataGrid.ItemsSource).Cast<DataRowView>().ToList();
					Assert.Equal(["id", "v", "w"], rows.Select(x => x["Name"]));
					Assert.Equal("varchar(10)", rows[1]["DataType"]);

					// 설명만 바꿔도 키 컬럼에 ALTER가 나가지 않는다.
					rows[0]["Description"] = "아이디";
					PressSave(view, rows[0]);
					Assert.Equal("아이디", db.Manager().GetTableInfo("t").GetColumn("id").Description);

					// 형식/NULL 여부 변경 + 키 추가 → ALTER COLUMN 후 PK 재생성(기존 CLUSTERED 유지).
					rows[1]["DataType"] = "varchar(20)";
					rows[1]["NotNull"] = true;
					rows[1]["Key"] = true;
					PressSave(view, rows[1]);

					var info = db.Manager().GetTableInfo("t");
					Assert.Equal("varchar(20)", info.GetColumn("v").ToTypeString());
					Assert.True(info.GetColumn("v").IsNotNull);
					Assert.Equal(["id", "v"], info.KeyColumns.Select(x => x.Name));
					Assert.Equal("CLUSTERED", db.Scalar("SELECT type_desc FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.t') AND is_primary_key = 1"));
					Assert.Equal("varchar(20)", rows[1]["DataTypePrev"]);

					// 이름 변경
					rows[2]["Name"] = "w2";
					PressSave(view, rows[2]);
					Assert.NotNull(db.Manager().GetTableInfo("t").FindColumn("w2"));
				}
				finally
				{
					view.Close();
				}
			});
		}
	}
}
