using AvalonDock.Controls;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.Extensions;

using System.Data;
using System.Windows;
using System.Windows.Controls;

namespace SqlServerWorkspace.Views
{
	public class TableEditView_ColumnDataGrid
	{
		public string Name { get; set; } = string.Empty;
		public string DataType { get; set; } = string.Empty;
		public string Description { get; set; } = string.Empty;
		public bool Key { get; set; }
		public bool NotNull { get; set; }

		public string NamePrev { get; set; } = string.Empty;
		public string DataTypePrev { get; set; } = string.Empty;
		public string DescriptionPrev { get; set; } = string.Empty;
		public bool KeyPrev { get; set; }
		public bool NotNullPrev { get; set; }
	}

	/// <summary>
	/// NewTableView.xaml에 대한 상호 작용 논리
	/// </summary>
	public partial class TableEditView : Window
	{
		public SqlManager Manager = default!;
		public string TableName = string.Empty;

		/// <summary>
		/// Make로 새로 만든 테이블 이름. 트리에서 새 노드를 선택할 때 쓴다.
		/// </summary>
		public string CreatedTableName { get; private set; } = string.Empty;
		private bool isModify = false;
		private DataTable columnDataTable = new();

		public TableEditView()
		{
			InitializeComponent();
			InitializeDataTable();
			ColumnDataGrid.RowDuplicated += ColumnDataGrid_RowDuplicated;
		}

		/// <summary>
		/// 복제한 행은 새 컬럼이다. 숨은 Prev 값(서버의 원래 이름 등)까지 복사되면 그 행의 Save/Delete가
		/// 원본 컬럼을 바꾸거나 지웠다(Phone을 복제해 Phone2로 고친 행을 지우면 실제 Phone이 지워짐).
		/// </summary>
		private void ColumnDataGrid_RowDuplicated(object? sender, DataRow row)
		{
			row["NamePrev"] = string.Empty;
			row["DataTypePrev"] = string.Empty;
			row["DescriptionPrev"] = string.Empty;
			row["KeyPrev"] = false;
			row["NotNullPrev"] = false;
		}

		/// <summary>
		/// 같은 서버 컬럼(NamePrev)을 가리키는 다른 행이 있는지. 있으면 어느 행이 그 컬럼인지 알 수 없으므로 저장/삭제하지 않는다.
		/// </summary>
		private bool HasOtherRowForSameColumn(DataRowView rowView, string namePrev)
		{
			return namePrev.Length > 0 && columnDataTable.DefaultView.Cast<DataRowView>()
				.Any(x => !ReferenceEquals(x.Row, rowView.Row) && string.Equals(x["NamePrev"]?.ToString(), namePrev, StringComparison.OrdinalIgnoreCase));
		}

		private void InitializeDataTable()
		{
			columnDataTable.Columns.Add("Name", typeof(string));
			columnDataTable.Columns.Add("DataType", typeof(string));
			columnDataTable.Columns.Add("Description", typeof(string));
			columnDataTable.Columns.Add("Key", typeof(bool));
			columnDataTable.Columns.Add("NotNull", typeof(bool));
			columnDataTable.Columns.Add("NamePrev", typeof(string));
			columnDataTable.Columns.Add("DataTypePrev", typeof(string));
			columnDataTable.Columns.Add("DescriptionPrev", typeof(string));
			columnDataTable.Columns.Add("KeyPrev", typeof(bool));
			columnDataTable.Columns.Add("NotNullPrev", typeof(bool));
		}

		private void Window_Loaded(object sender, RoutedEventArgs e)
		{
			ColumnDataGrid.ItemsSource = columnDataTable.DefaultView;

			if (TableName != string.Empty)
			{
				isModify = true;
				var result = Manager.GetTableInfo(TableName);
				TableNameTextBox.Text = result.Name;

				foreach (var column in result.Columns)
				{
					var row = columnDataTable.NewRow();
					row["Name"] = column.Name;
					row["DataType"] = column.ToTypeString();
					row["Description"] = column.Description;
					row["Key"] = column.IsKey;
					row["NotNull"] = column.IsNotNull;
					row["NamePrev"] = column.Name;
					row["DataTypePrev"] = column.ToTypeString();
					row["DescriptionPrev"] = column.Description;
					row["KeyPrev"] = column.IsKey;
					row["NotNullPrev"] = column.IsNotNull;

					columnDataTable.Rows.Add(row);
				}
			}

			if (isModify)
			{
				Title = "Modify Table";
				ModifyButton.Visibility = Visibility.Collapsed;
				CancelButton.Visibility = Visibility.Collapsed;
				MakeButton.Visibility = Visibility.Collapsed;
				TextButton.Visibility = Visibility.Collapsed;
			}
			else
			{
				Title = "Make Table";
				ModifyButton.Visibility = Visibility.Collapsed;
				CancelButton.Visibility = Visibility.Collapsed;
				SaveColumn.Visibility = Visibility.Collapsed;
				DeleteColumn.Visibility = Visibility.Collapsed;
			}

			// 체크박스 이벤트 처리는 데이터바인딩으로 자동 처리됨
		}

		private List<TableColumnInfo> MakeTableColumnInfo()
		{
			var columns = new List<TableColumnInfo>();

			foreach (DataRowView rowView in columnDataTable.DefaultView)
			{
				var name = rowView["Name"]?.ToString() ?? string.Empty;
				if (name == string.Empty)
				{
					continue;
				}

				var dataType = rowView["DataType"]?.ToString() ?? string.Empty;
				var description = rowView["Description"]?.ToString() ?? string.Empty;
				var _key = rowView["Key"]?.ToString() ?? string.Empty;
				var key = _key == "True";
				var _notNull = rowView["NotNull"]?.ToString() ?? string.Empty;
				var notNull = _notNull == "True";

				columns.Add(new TableColumnInfo(name, dataType, key, notNull, description));
			}

			return columns;
		}

		private void TextButton_Click(object sender, RoutedEventArgs e)
		{
			Common.SetClipboardText(Manager.GetNewTableQuery(TableNameTextBox.Text, MakeTableColumnInfo()));
		}

		private void MakeButton_Click(object sender, RoutedEventArgs e)
		{
			var tableName = TableNameTextBox.Text.Trim();
			if (string.IsNullOrEmpty(tableName))
			{
				MessageBox.Show("테이블 이름을 입력하세요.");
				return;
			}

			var result = Manager.MakeTable(tableName, MakeTableColumnInfo());
			if (result != string.Empty)
			{
				MessageBox.Show(result);
				return;
			}

			CreatedTableName = SqlObjectName.FromDisplayName(tableName).DisplayName;
			DialogResult = true;
			Close();
		}

		private void ModifyButton_Click(object sender, RoutedEventArgs e)
		{
			var result = Manager.Rename(TableName, TableNameTextBox.Text); // 테이블명 변경
			if (result != string.Empty)
			{
				MessageBox.Show(result);
				return;
			}

			DialogResult = true;
			Close();
		}

		private void CancelButton_Click(object sender, RoutedEventArgs e)
		{
			DialogResult = false;
			Close();
		}

		private void ColumnDataGrid_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
		{
			var scrollViewer = ColumnDataGrid.FindParent<ScrollViewer>();
			if (scrollViewer != null)
			{
				scrollViewer.ScrollToVerticalOffset(scrollViewer.VerticalOffset - e.Delta / 3);
				e.Handled = true;
			}
		}

		private void ColumnSaveButton_Click(object sender, RoutedEventArgs e)
		{
			if (sender is not Button button || button.FindParent<DataGridRow>()?.DataContext is not DataRowView rowView)
				return;

			var isNotNull = rowView["NotNull"] is bool b && b;
			var isNotNullPrev = rowView["NotNullPrev"] is bool bp && bp;
			var name = rowView["Name"]?.ToString()?.Trim() ?? string.Empty;
			var dataType = rowView["DataType"]?.ToString()?.Trim() ?? string.Empty;
			var dataTypePrev = rowView["DataTypePrev"]?.ToString() ?? string.Empty;

			if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dataType))
			{
				MessageBox.Show("No column name or data type");
				return;
			}

			var namePrev = rowView["NamePrev"]?.ToString() ?? string.Empty;
			var description = rowView["Description"]?.ToString() ?? string.Empty;
			var descriptionPrev = rowView["DescriptionPrev"]?.ToString() ?? string.Empty;

			if (HasOtherRowForSameColumn(rowView, namePrev))
			{
				MessageBox.Show($"'{namePrev}' 컬럼을 가리키는 행이 둘 이상입니다. 창을 다시 열어 주세요.");
				return;
			}

			string? result = string.Empty;

			// 1. 컬럼 추가 / 수정
			if (namePrev == string.Empty) // 신규 컬럼
			{
				result = Manager.AddColumn(TableName, name, dataType, description, isNotNull);
			}
			else // 기존 컬럼 수정
			{
				var descriptionToUpdate = description == descriptionPrev ? null : description;

				// 형식이나 NULL 여부가 바뀌었을 때만 ALTER COLUMN을 실행한다(바뀌지 않은 키 컬럼에 ALTER하면 실패할 수 있다).
				var isTypeChanged = !dataType.Equals(dataTypePrev, StringComparison.OrdinalIgnoreCase) || isNotNull != isNotNullPrev;
				result = Manager.ModifyColumn(TableName, namePrev, name, isTypeChanged ? dataType : null, descriptionToUpdate, isTypeChanged ? isNotNull : null);
			}

			if (result != string.Empty)
			{
				MessageBox.Show(result);
				return;
			}

			// 이 행은 서버에 반영됐다. 이후 비교는 서버의 이름으로 한다.
			rowView["NamePrev"] = name;
			rowView["DataTypePrev"] = dataType;
			rowView["DescriptionPrev"] = description;
			rowView["NotNullPrev"] = rowView["NotNull"];

			// 2. 기본키 구성이 바뀌었으면 다시 만든다. 이름을 바꾼 뒤에 서버에서 읽어 비교한다.
			// 예전에는 이름을 바꾸기 전에 읽어서, 키 컬럼 이름만 바꿔도 기본키가 바뀐 것으로 보고 외래키 삭제를 묻고 PK를 다시 만들었다.
			var checkedKeyNames = GetCheckedKeyColumnNames();
			var primaryKeyNames = Manager.GetTablePrimaryKeyNames(TableName).ToList();

			// 순서가 아니라 구성으로 비교한다. 예전에는 순서만 달라도 PK를 다시 만들면서
			// 이 테이블을 참조하는 외래키를 전부 조용히 지웠다.
			if (IsPrimaryKeyChanged(checkedKeyNames, primaryKeyNames))
			{
				var foreignKeys = Manager.GetReferencingForeignKeys(TableName);
				if (foreignKeys.Count > 0 && !UserPrompt.Confirm(
					$"기본키를 바꾸려면 이 테이블을 참조하는 외래키 {foreignKeys.Count}개를 삭제해야 합니다. 삭제된 외래키는 다시 만들어지지 않습니다.{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, foreignKeys)}{Environment.NewLine}{Environment.NewLine}계속할까요?",
					"Primary Key"))
				{
					// 컬럼 변경은 이미 반영됐다. 키 체크 상태만 서버 상태로 돌린다.
					ResetKeyChecks(primaryKeyNames);
					return;
				}

				// 실패하면 아무것도 바뀌지 않는다(한 트랜잭션). 체크 상태도 서버 상태로 돌린다.
				result = Manager.SetPrimaryKey(TableName, checkedKeyNames);
				if (!string.IsNullOrEmpty(result))
				{
					ResetKeyChecks(primaryKeyNames);
					MessageBox.Show($"PK 변경 실패: {result}");
					return;
				}
			}

			foreach (DataRowView item in columnDataTable.DefaultView)
			{
				item["KeyPrev"] = item["Key"];
			}
		}

		/// <summary>
		/// Key를 체크한 컬럼들의 서버 이름. 아직 저장하지 않은 이름 변경은 서버에 없으므로 원래 이름(NamePrev)을 쓴다.
		/// </summary>
		private List<string> GetCheckedKeyColumnNames()
		{
			var names = new List<string>();
			foreach (DataRowView item in columnDataTable.DefaultView)
			{
				if (item["Key"] is not true)
				{
					continue;
				}

				var namePrev = item["NamePrev"]?.ToString() ?? string.Empty;
				var name = namePrev.Length > 0 ? namePrev : item["Name"]?.ToString()?.Trim() ?? string.Empty;
				if (!string.IsNullOrWhiteSpace(name))
				{
					names.Add(name);
				}
			}
			return names;
		}

		private void ResetKeyChecks(List<string> primaryKeyNames)
		{
			foreach (DataRowView item in columnDataTable.DefaultView)
			{
				var namePrev = item["NamePrev"]?.ToString() ?? string.Empty;
				var isKey = namePrev.Length > 0 && primaryKeyNames.Contains(namePrev, StringComparer.OrdinalIgnoreCase);
				item["Key"] = isKey;
				item["KeyPrev"] = isKey;
			}
		}

		/// <summary>
		/// 기본키 구성이 바뀌었는지. 순서가 아니라 구성으로 비교한다(컬럼 이름은 대소문자 무시).
		/// </summary>
		public static bool IsPrimaryKeyChanged(IEnumerable<string> checkedKeyNames, IEnumerable<string> currentKeyNames)
		{
			return !new HashSet<string>(checkedKeyNames, StringComparer.OrdinalIgnoreCase).SetEquals(currentKeyNames);
		}

		private void ColumnDeleteButton_Click(object sender, RoutedEventArgs e)
		{
			if (sender is not Button button)
			{
				return;
			}

			var row = button.FindParent<DataGridRow>();
			if (row?.DataContext is not DataRowView rowView)
			{
				return;
			}

			// 서버에 있는 원래 이름으로 지운다. 예전에는 그리드에서 고친(저장 전) 이름으로 지워서,
			// Phone2를 Phone으로 고쳐 쓴 행을 지우면 실제 Phone 컬럼이 지워졌다.
			var namePrev = rowView["NamePrev"]?.ToString() ?? string.Empty;
			if (namePrev == string.Empty)
			{
				// 아직 저장하지 않은 새 컬럼은 그리드에서만 지운다.
				rowView.Delete();
				return;
			}

			if (HasOtherRowForSameColumn(rowView, namePrev))
			{
				MessageBox.Show($"'{namePrev}' 컬럼을 가리키는 행이 둘 이상입니다. 창을 다시 열어 주세요.");
				return;
			}

			if (!UserPrompt.Confirm($"'{namePrev}' 컬럼을 삭제할까요? 컬럼의 데이터도 함께 지워집니다.", "Delete Column"))
			{
				return;
			}

			var result = Manager.DropColumn(TableName, namePrev);
			if (result != string.Empty)
			{
				MessageBox.Show(result);
				return;
			}

			// DataTable에서 행 제거
			rowView.Delete();
		}

		private void ColumnDataGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
		{
			if (e.EditAction == DataGridEditAction.Commit)
			{
				if (e.Column.Header.ToString() == "Key" || e.Column.Header.ToString() == "NotNull")
				{
					if (e.EditingElement is CheckBox checkBox && e.Row.DataContext is DataRowView rowView)
					{
						if (e.Column.Header.ToString() == "Key")
							rowView["Key"] = checkBox.IsChecked ?? false;
						else if (e.Column.Header.ToString() == "NotNull")
							rowView["NotNull"] = checkBox.IsChecked ?? false;
					}
					Dispatcher.BeginInvoke(new Action(() =>
					{
						if (Manager != null && !string.IsNullOrEmpty(TableNameTextBox?.Text))
						{
							var columns = MakeTableColumnInfo();
							QueryTextBox.Text = Manager.GetNewTableQuery(TableNameTextBox.Text, columns);
						}
					}), System.Windows.Threading.DispatcherPriority.Background);
				}
				else if (e.EditingElement is TextBox textBox && e.Row.DataContext is DataRowView rowView)
				{
					var columnName = e.Column.Header.ToString();

					// Prev 값은 불러올 때와 저장에 성공했을 때만 바꾼다(서버의 상태).
					// 예전에는 편집할 때마다 고치기 전 값을 Prev에 넣어, 새 행의 이름을 두 번 고치면 새 컬럼을 추가하지 않고 없는 컬럼의 이름을 바꾸려 했고,
					// 비어 있던 설명을 두 번 고쳐 처음 값으로 되돌리면 바뀐 것이 없다고 보고 저장하지 않았다.
					switch (columnName)
					{
						case "Data Type":
							string input = textBox.Text.Trim().ToLower();
							string convertedType = input;

							if (input == "i")
							{
								convertedType = "int";
							}
							else if (input == "d")
							{
								convertedType = "datetime";
							}
							else if (DecimalLengthRegex().IsMatch(input))
							{
								convertedType = $"decimal({input})";
							}
							else if (int.TryParse(input, out _))
							{
								convertedType = $"varchar({input})";
							}

							textBox.Text = convertedType;
							rowView["DataType"] = convertedType;
							break;
					}
					Dispatcher.BeginInvoke(new Action(() =>
					{
						if (Manager != null && !string.IsNullOrEmpty(TableNameTextBox?.Text))
						{
							var columns = MakeTableColumnInfo();
							QueryTextBox.Text = Manager.GetNewTableQuery(TableNameTextBox.Text, columns);
						}
					}), System.Windows.Threading.DispatcherPriority.Background);
				}
			}
		}

		private void TableNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
		{
			UpdateQuery();
		}

		private void ColumnDataGrid_CurrentCellChanged(object sender, EventArgs e)
		{
			UpdateQuery();
		}

		private void UpdateQuery()
		{
			if (Manager == null || string.IsNullOrEmpty(TableNameTextBox?.Text))
			{
				return;
			}

			Dispatcher.BeginInvoke(new Action(() =>
			{
				try
				{
					var columns = MakeTableColumnInfo();
					if (columns.Count > 0 || !isModify)
					{
						QueryTextBox.Text = Manager.GetNewTableQuery(TableNameTextBox.Text, columns);
					}
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"Query generation error: {ex.Message}");
					QueryTextBox.Text = ""; // 오류 시 빈 문자열
				}
			}), System.Windows.Threading.DispatcherPriority.Background);
		}

		[System.Text.RegularExpressions.GeneratedRegex(@"^\d+,\d+$")]
		private static partial System.Text.RegularExpressions.Regex DecimalLengthRegex();
	}
}