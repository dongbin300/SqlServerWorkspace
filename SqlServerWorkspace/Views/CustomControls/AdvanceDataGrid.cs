using SqlServerWorkspace.Extensions;

using System.Data;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;

namespace SqlServerWorkspace.Views.CustomControls
{
	public class AdvanceDataGrid : DataGrid
	{
		public AdvanceDataGrid()
		{
			MouseRightButtonUp += DataGrid_MouseRightButtonUp;
			PreviewKeyDown += DataGrid_PreviewKeyDown;
			PreviewMouseLeftButtonDown += DataGrid_PreviewMouseLeftButtonDown;
			LoadingRow += DataGrid_LoadingRow;
		}

		/// <summary>
		/// 셀 템플릿 안의 CheckBox 같은 컨트롤은 첫 클릭이 셀 선택/포커스 이동에 소비되면서
		/// 마우스 캡처가 끊겨 두 번 눌러야 동작한다.
		/// 클릭이 컨트롤에 닿기 전에 셀을 먼저 포커스시켜 한 번에 동작하게 만든다.
		/// </summary>
		private void DataGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
		{
			if (e.OriginalSource is not DependencyObject source)
			{
				return;
			}

			var cell = source.FindParent<DataGridCell>();
			if (cell == null || cell.IsFocused || cell.IsEditing)
			{
				return;
			}

			cell.Focus();
		}

		/// <summary>
		/// 셀 편집 중(커서가 깜빡이는 상태)인지 여부.
		/// </summary>
		private static bool IsEditingCellText()
		{
			return Keyboard.FocusedElement is TextBoxBase;
		}

		/// <summary>
		/// 그리드 컬럼이 가리키는 DataTable 컬럼 이름. 바인딩 경로가 [이름] 형태여도 대괄호를 벗겨 찾는다.
		/// 예전에는 경로를 그대로 컬럼 이름으로 써서 [이름] 형태로 묶인 그리드에서는 붙여넣기/지우기가 조용히 무시됐다.
		/// </summary>
		internal static string? GetBoundColumnName(DataGridColumn column, DataTable table)
		{
			var candidates = new List<string>();
			if (!string.IsNullOrEmpty(column.SortMemberPath))
			{
				candidates.Add(column.SortMemberPath);
			}

			if (column is DataGridBoundColumn { Binding: Binding binding } && binding.Path?.Path is { Length: > 0 } path)
			{
				if (path.Length > 1 && path.StartsWith('[') && path.EndsWith(']'))
				{
					candidates.Add(path[1..^1]);
				}
				candidates.Add(path);
			}

			return candidates.FirstOrDefault(table.Columns.Contains);
		}

		/// <summary>
		/// 메뉴 동작의 대상 행. 셀 선택 모드에서는 SelectedItem이 비어 있으므로 선택된 셀/현재 셀의 행을 쓴다.
		/// 예전에는 행 머리글로 행 전체를 선택하지 않으면 Copy/Paste/Duplicate/Delete 메뉴가 아무 일도 하지 않았다.
		/// </summary>
		private DataRowView? GetTargetRowView()
		{
			return SelectedItem as DataRowView
				?? SelectedCells.Select(x => x.Item).OfType<DataRowView>().FirstOrDefault()
				?? CurrentItem as DataRowView;
		}

		private DataGridColumn? GetColumnByDisplayIndex(int displayIndex)
		{
			return Columns.FirstOrDefault(x => x.DisplayIndex == displayIndex);
		}

		private void DataGrid_LoadingRow(object? sender, DataGridRowEventArgs e)
		{
			e.Row.Header = (e.Row.GetIndex() + 1).ToString();
		}

		private void DataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
		{
			var isControlDown = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
			var isShiftDown = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

			// 셀 편집 중에는 Ctrl+C/V, Delete 모두 텍스트 편집용이다.
			// 예전에는 조건 없이 가로채서, 커서가 깜빡이는 상태에서 Delete를 눌러도
			// 오른쪽 글자가 지워지지 않고 셀 값이 통째로 비워졌다.
			if (IsEditingCellText())
			{
				return;
			}

			// Ctrl+Shift+C를 Ctrl+C보다 먼저 판정해야 한다. 반대면 전체 복사가 영원히 실행되지 않는다.
			if (e.Key == Key.C && isControlDown && isShiftDown)
			{
				CopyAllData();
				e.Handled = true;
			}
			else if (e.Key == Key.C && isControlDown)
			{
				CopyContent();
				e.Handled = true;
			}
			else if (e.Key == Key.V && isControlDown)
			{
				if (!IsReadOnly)
				{
					PasteClipboardContent();
				}
				e.Handled = true;
			}
			else if (e.Key == Key.Delete)
			{
				if (!IsReadOnly)
				{
					DeleteSelectedCells();
				}
				e.Handled = true;
			}
		}

		private void DataGrid_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
		{
			var contextMenu = new ContextMenu();

			// 선택된 행 복사 메뉴
			var copyMenuItem = new MenuItem { Header = "Copy" };
			copyMenuItem.Click += (s, args) =>
			{
				if (GetTargetRowView() is not DataRowView dataRowView)
				{
					return;
				}

				Common.SetClipboardText(string.Join('\t', dataRowView.Row.ItemArray.Select(GetFormattedValue)));
			};
			contextMenu.Items.Add(copyMenuItem);

			// 전체 데이터 복사 메뉴
			var copyAllMenuItem = new MenuItem { Header = "Copy All Data" };
			copyAllMenuItem.Click += (s, args) => CopyAllData();
			contextMenu.Items.Add(copyAllMenuItem);

			if (!IsReadOnly)
			{
				var pasteMenuItem = new MenuItem { Header = "Paste", IsEnabled = Clipboard.ContainsText() };
				pasteMenuItem.Click += (s, args) => PasteClipboardContent();
				contextMenu.Items.Add(pasteMenuItem);

				var duplicateMenuItem = new MenuItem { Header = "Duplicate" };
				duplicateMenuItem.Click += (s, args) => DuplicateRow();
				contextMenu.Items.Add(duplicateMenuItem);

				var deleteMenuItem = new MenuItem { Header = "Delete" };
				deleteMenuItem.Click += (s, args) => DeleteRows();
				contextMenu.Items.Add(deleteMenuItem);
			}

			contextMenu.IsOpen = true;
		}

		/// <summary>
		/// 대상 행을 복제해 바로 아래(테이블 기준)에 넣는다.
		/// </summary>
		internal void DuplicateRow()
		{
			if (ItemsSource is not DataView { Table: DataTable table } || GetTargetRowView() is not DataRowView dataRowView)
			{
				return;
			}

			var selectedRow = dataRowView.Row;
			var newRow = table.NewRow();
			newRow.ItemArray = (object?[])selectedRow.ItemArray.Clone();

			// 정렬된 화면 순서(SelectedIndex)가 아니라 테이블 안에서 원본 행 바로 뒤에 넣는다.
			var tableIndex = table.Rows.IndexOf(selectedRow);
			table.Rows.InsertAt(newRow, tableIndex < 0 ? table.Rows.Count : tableIndex + 1);

			RowDuplicated?.Invoke(this, newRow);
		}

		/// <summary>
		/// Duplicate로 새 행을 넣은 뒤. 숨은 컬럼(원래 이름 등)까지 복사되므로, 그대로 두면 안 되는 값은 여기서 지운다.
		/// </summary>
		public event EventHandler<DataRow>? RowDuplicated;

		/// <summary>
		/// 행 머리글로 여러 행을 골랐으면 모두, 아니면 대상 행 하나를 지운다(저장 전까지는 표시만 바뀐다).
		/// </summary>
		internal void DeleteRows()
		{
			var rows = SelectedItems.OfType<DataRowView>().ToList();
			if (rows.Count == 0 && GetTargetRowView() is DataRowView target)
			{
				rows.Add(target);
			}

			foreach (var rowView in rows)
			{
				rowView.Row.Delete();
			}
		}

		private void CopyContent()
		{
			try
			{
				if (Items.Count == 0) return;

				if (SelectedCells.Count == 0)
				{
					MessageBox.Show("복사할 데이터를 선택해주세요.");
					return;
				}

				Common.SetClipboardText(BuildSelectedCellsText());
			}
			catch (Exception ex)
			{
				MessageBox.Show($"복사 중 오류가 발생했습니다: {ex.Message}");
			}
		}

		/// <summary>
		/// 선택한 셀을 행은 줄바꿈, 열은 탭으로 이어 붙인다(화면에 보이는 행/열 순서).
		/// </summary>
		internal string BuildSelectedCellsText()
		{
			var cellGroups = SelectedCells
				.Where(cell => cell.Item != CollectionView.NewItemPlaceholder)
				.GroupBy(cell => cell.Item)
				.OrderBy(group => Items.IndexOf(group.Key));

			var clipboardText = new StringBuilder();
			foreach (var group in cellGroups)
			{
				var values = group
					.OrderBy(cell => cell.Column.DisplayIndex)
					.Select(cell => GetFormattedValue(GetCellValueFromDataItem(cell.Item, cell.Column)));

				clipboardText.AppendLine(string.Join("\t", values));
			}

			return clipboardText.ToString().TrimEnd('\r', '\n');
		}

		/// <summary>
		/// 데이터 아이템에서 셀 값을 가져온다. DataRowView면 화면이 아닌 원본 값을 쓴다(가상화된 행도 정확).
		/// </summary>
		private static object GetCellValueFromDataItem(object dataItem, DataGridColumn column)
		{
			if (dataItem is DataRowView rowView && GetBoundColumnName(column, rowView.Row.Table) is string columnName)
			{
				return rowView[columnName];
			}

			return column.GetCellContent(dataItem) switch
			{
				TextBlock textBlock => textBlock.Text,
				TextBox textBox => textBox.Text,
				ContentControl contentControl => contentControl.Content?.ToString() ?? string.Empty,
				_ => string.Empty
			};
		}

		/// <summary>
		/// 데이터 형식에 맞게 값 포맷팅
		/// </summary>
		internal static string GetFormattedValue(object? value)
		{
			return value switch
			{
				null => string.Empty,
				DBNull => string.Empty,
				// 소수 초는 있는 만큼만(최대 7자리) 쓴다. 예전에는 밀리초 아래(datetime2)가 잘려 붙여넣으면 값이 바뀌었다.
				DateTime dateTime => dateTime.ToString(DataTableExtension.DateTimeFormat, CultureInfo.InvariantCulture),
				DateTimeOffset dateTimeOffset => dateTimeOffset.ToString(DataTableExtension.DateTimeOffsetFormat, CultureInfo.InvariantCulture),
				byte[] bytes => "0x" + Convert.ToHexString(bytes),
				_ => value.ToString() ?? string.Empty
			};
		}

		/// <summary>
		/// 전체 데이터를 복사하는 기능 (Ctrl+Shift+C)
		/// UI에 표시된 데이터가 아닌 전체 데이터 소스를 기준으로 복사
		/// 대용량 데이터를 처리할 수 있도록 최적화
		/// </summary>
		private void CopyAllData()
		{
			try
			{
				if (ItemsSource is not DataView dataView || dataView.Table == null)
				{
					MessageBox.Show("데이터를 찾을 수 없습니다.");
					return;
				}

				var table = dataView.Table;
				var rowCount = table.Rows.Count;
				var colCount = table.Columns.Count;

				// 대용량 데이터 경고
				if (rowCount > 10000)
				{
					var result = MessageBox.Show(
						$"데이터가 {rowCount:N0}개 행으로 매우 많습니다.\n복사하는데 시간이 걸릴 수 있습니다.\n계속하시겠습니까?",
						"대용량 데이터 복사",
						MessageBoxButton.YesNo,
						MessageBoxImage.Warning);

					if (result != MessageBoxResult.Yes)
						return;
				}

				// 예상 크기 계산 (메모리 최적화)
				var estimatedSize = (long)rowCount * colCount * 50; // 평균 50자 예상
				if (estimatedSize > 50 * 1024 * 1024) // 50MB 초과 시
				{
					MessageBox.Show("데이터가 너무 많아 클립보드에 복사할 수 없습니다.\n데이터를 필터링하거나 여러 번에 나누어 복사해주세요.",
						"복사 제한", MessageBoxButton.OK, MessageBoxImage.Warning);
					return;
				}

				Common.SetClipboardText(BuildAllDataText(dataView));
			}
			catch (OutOfMemoryException)
			{
				MessageBox.Show("메모리가 부족합니다.\n데이터를 필터링하거나 일부만 선택해서 복사해주세요.",
					"메모리 부족", MessageBoxButton.OK, MessageBoxImage.Error);
			}
			catch (Exception ex)
			{
				MessageBox.Show($"복사 중 오류가 발생했습니다: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
			}
		}

		/// <summary>
		/// 머리글 + 모든 행. 화면의 정렬 순서를 따르고 지운(Deleted) 행은 뺀다.
		/// 예전에는 테이블의 Rows를 그대로 돌아 정렬이 무시됐고, 지운 행에 접근하면 예외가 났다.
		/// </summary>
		internal static string BuildAllDataText(DataView dataView)
		{
			var table = dataView.Table!;
			var clipboardText = new StringBuilder();

			clipboardText.AppendLine(string.Join("\t", table.Columns.Cast<DataColumn>().Select(column => column.ColumnName)));

			var values = new string[table.Columns.Count];
			foreach (DataRowView rowView in dataView)
			{
				for (int i = 0; i < values.Length; i++)
				{
					values[i] = GetFormattedValue(rowView[i]);
				}
				clipboardText.AppendLine(string.Join("\t", values));
			}

			return clipboardText.ToString().TrimEnd('\r', '\n');
		}

		/// <summary>
		/// 테이블 데이터를 복사 붙여넣기로 간단 입력
		/// 행은 줄바꿈, 열은 탭으로 구분
		/// </summary>
		internal void PasteClipboardContent()
		{
			PasteText(Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty);
		}

		internal void PasteText(string clipboardText)
		{
			try
			{
				string[] lines = clipboardText.Split(["\r\n", "\n"], StringSplitOptions.None);
				// 마지막 줄바꿈 뒤의 빈 줄은 버린다(엑셀 복사 형식).
				if (lines.Length > 0 && lines[^1].Length == 0)
				{
					lines = lines[..^1];
				}

				if (lines.Length == 0 || SelectedCells.Count == 0)
					return;

				if (ItemsSource is not DataView { Table: DataTable table } dataView)
					return;

				var startCell = SelectedCells
					.Where(x => x.Item != CollectionView.NewItemPlaceholder)
					.OrderBy(x => Items.IndexOf(x.Item))
					.ThenBy(x => x.Column.DisplayIndex)
					.FirstOrDefault();

				int startColIndex = startCell.Column?.DisplayIndex ?? SelectedCells[0].Column.DisplayIndex;

				// 1. 값부터 모두 바꿔 본다. 하나라도 넣을 수 없으면 아무것도 바꾸지 않는다(예전에는 중간까지만 들어가고 빈 행이 남았다).
				var writes = new List<(int Line, string Column, object Value)>();
				for (int i = 0; i < lines.Length; i++)
				{
					var values = lines[i].Split('\t');

					for (int j = 0; j < values.Length; j++)
					{
						var column = GetColumnByDisplayIndex(startColIndex + j);
						if (column == null)
							break;

						if (column.IsReadOnly || GetBoundColumnName(column, table) is not string columnName || table.Columns[columnName]!.ReadOnly)
							continue;

						var columnType = table.Columns[columnName]!.DataType;
						try
						{
							// 빈 칸은 NULL로 넣는다. 예전에는 숫자 컬럼에 빈 문자열을 넣으려다 예외가 나서 붙여넣기가 중간에 멈췄다.
							writes.Add((i, columnName, values[j].Length == 0
								? DBNull.Value
								: columnType == typeof(string) ? values[j] : ConvertValue(values[j], columnType)));
						}
						catch
						{
							UserPrompt.Alert($"'{values[j]}'을(를) {columnName}({columnType.Name}) 컬럼에 넣을 수 없습니다. 붙여넣지 않았습니다.");
							return;
						}
					}
				}

				// 2. 대상 행을 먼저 정해 둔다. 정렬된 그리드는 새 행을 넣거나 정렬 컬럼에 값을 쓰는 순간 화면 순서가 바뀐다.
				// 예전에는 화면 순서(인덱스)로 행을 찾아, 정렬한 상태에서 붙여넣으면 엉뚱한 기존 행을 덮어쓰고 새 행은 빈 채로 남았다.
				var viewRows = dataView.Cast<DataRowView>().Select(x => x.Row).ToList();
				var startRowIndex = startCell.Item is DataRowView startRowView ? viewRows.IndexOf(startRowView.Row) : -1;
				if (startRowIndex < 0)
				{
					startRowIndex = viewRows.Count;
				}

				// 끝을 넘는 줄은 새 행을 만든다. 쓸 값이 없는 줄(읽기 전용 컬럼에만 붙여넣은 줄)은 빈 행을 만들지 않는다.
				// 빈 행이 남으면 저장할 때 INSERT ... DEFAULT VALUES로 들어갔다.
				var linesWithValues = writes.Select(x => x.Line).ToHashSet();
				var targetRows = new DataRow?[lines.Length];
				for (int i = 0; i < lines.Length; i++)
				{
					var index = startRowIndex + i;
					if (index < viewRows.Count)
					{
						targetRows[i] = viewRows[index];
					}
					else if (linesWithValues.Contains(i))
					{
						var newRow = table.NewRow();
						table.Rows.Add(newRow);
						targetRows[i] = newRow;
					}
				}

				// 3. 정해 둔 행에 쓴다.
				foreach (var (line, columnName, value) in writes)
				{
					targetRows[line]![columnName] = value;
				}
			}
			catch (Exception ex)
			{
				MessageBox.Show(ex.Message);
			}
		}

		private static object ConvertValue(string text, Type type)
		{
			if (type == typeof(Guid))
			{
				return Guid.Parse(text);
			}

			if (type == typeof(byte[]))
			{
				var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
				return Convert.FromHexString(hex);
			}

			if (type == typeof(TimeSpan))
			{
				return TimeSpan.Parse(text);
			}

			if (type == typeof(DateTimeOffset))
			{
				return DateTimeOffset.Parse(text);
			}

			if (type == typeof(bool))
			{
				return text switch
				{
					"1" => true,
					"0" => false,
					_ => bool.Parse(text)
				};
			}

			return Convert.ChangeType(text, type);
		}

		private void DeleteSelectedCells()
		{
			try
			{
				foreach (var selectedCell in SelectedCells)
				{
					if (selectedCell.Item is DataRowView rowView &&
						selectedCell.Column is { IsReadOnly: false } column &&
						GetBoundColumnName(column, rowView.Row.Table) is string columnName &&
						!rowView.Row.Table.Columns[columnName]!.ReadOnly)
					{
						rowView[columnName] = DBNull.Value;
					}
				}
			}
			catch (Exception ex)
			{
				MessageBox.Show(ex.Message);
			}
		}
	}
}
