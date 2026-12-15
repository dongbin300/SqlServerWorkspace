using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Extensions;

using System.Data;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlServerWorkspace.Views.Controls
{
	/// <summary>
	/// TableViewControl.xaml에 대한 상호 작용 논리
	/// </summary>
	public partial class TableViewControl : UserControl
	{
		private int wherePanelCounter = 1;
		private int orderPanelCounter = 1;
		private readonly List<StackPanel> wherePanels = [];
		private readonly List<StackPanel> orderPanels = [];

		/// <summary>
		/// 탭을 연 DB로 고정된 연결 사본.
		/// </summary>
		public SqlManager Manager { get; set; } = default!;

		/// <summary>
		/// 트리의 테이블 표시 이름(dbo는 생략, 그 외는 schema.name).
		/// </summary>
		public string Header { get; set; } = string.Empty;

		/// <summary>
		/// 마지막 조회 대상 테이블(표시 이름). 조회 결과가 테이블 하나로 연결되지 않으면 빈 문자열.
		/// </summary>
		public string SelectTableName { get; private set; } = string.Empty;

		/// <summary>
		/// 그리드에 바인딩된 결과. 편집 내용(행 상태)이 그대로 담긴다.
		/// </summary>
		public DataTable? CurrentTable { get; private set; }

		/// <summary>
		/// 그리드에 보이는 결과를 만든 조회. 저장할 수 있는 결과면 테이블 하나를 읽는 SELECT 하나다(SqlScript.FindEditableTable).
		/// </summary>
		public string LastQuery { get; private set; } = string.Empty;

		/// <summary>
		/// 지금 결과를 저장할 수 없는 이유. 저장할 수 있으면 빈 문자열.
		/// </summary>
		public string SaveUnavailableReason { get; private set; } = string.Empty;

		private TableInfo? _tableInfo;
		private bool isInitialized;
		private bool isBusy;
		private CancellationTokenSource? running;

		private readonly TaskCompletionSource<bool> initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);

		/// <summary>
		/// 처음 조회까지 끝나면 완료된다(테스트/후속 작업용).
		/// </summary>
		public Task<bool> InitialLoad => initialized.Task;

		public TableViewControl()
		{
			InitializeComponent();
		}

		/// <summary>
		/// AvalonDock은 탭을 바꿀 때마다 내용을 뗐다 붙여 Loaded가 여러 번 온다.
		/// 예전에는 그때마다 에디터를 다시 띄우고 처음 쿼리를 다시 실행해, 탭을 오가기만 해도 그리드에서 편집하던 내용이 사라졌다.
		/// </summary>
		private async void UserControl_Loaded(object sender, RoutedEventArgs e)
		{
			if (isInitialized)
			{
				return;
			}
			isInitialized = true;

			var query = TableQueryBuilder.BuildDefaultQuery(SqlObjectName.FromDisplayName(Header));

			var error = await WebView.InitializeEditorAsync(TabManager.UserDataFolder);
			if (error == null)
			{
				await WebView.SetEditorText(query);
			}
			else if (!isClosed)
			{
				// 에디터가 안 떠도 데이터는 볼 수 있게 조회는 그대로 한다.
				Common.Log($"{Header}: {error}", LogType.Error);
			}

			var success = !isClosed && await ExecuteQueryAsync(query);
			initialized.TrySetResult(success);
		}

		private bool isClosed;

		/// <summary>
		/// 탭을 닫을 때 진행 중인 조회를 취소하고 WebView2를 정리한다.
		/// </summary>
		public void Close()
		{
			isClosed = true;
			running?.Cancel();
			WebView?.Dispose();
		}

		/// <summary>
		/// 진행 중인 조회를 취소한다(Alt+Break/Ctrl+Break). 조회 중이 아니면 false.
		/// </summary>
		public bool CancelQuery()
		{
			if (running == null)
			{
				return false;
			}

			running.Cancel();
			return true;
		}

		/// <summary>
		/// 쿼리를 백그라운드에서 실행해 첫 결과를 그리드에 보여준다.
		/// 테이블 하나를 읽는 단순 조회일 때만 컬럼 정보(키/설명/형식)를 붙여 저장할 수 있게 한다(SqlScript.FindEditableTable).
		/// 결과가 없는 문장(UPDATE 등)이나 오류는 로그만 남기고 그리드는 그대로 둔다.
		/// </summary>
		public async Task<bool> ExecuteQueryAsync(string query)
		{
			if (isBusy || string.IsNullOrWhiteSpace(query))
			{
				return false;
			}

			SetBusy(true);
			running = new CancellationTokenSource();
			using var activity = Common.BeginActivity($"{Header} 조회", isCancellable: true);
			try
			{
				var manager = Manager;
				var cancellationToken = running.Token;
				var source = FindSaveTarget(query, manager, out var reason);

				var (result, tableInfo) = await Task.Run(() =>
				{
					var queryResult = manager.ExecuteMultipleQueries(SqlScript.NormalizeNewLines(query), cancellationToken);

					TableInfo? info = null;
					if (source != null && queryResult.HasTables)
					{
						try
						{
							info = manager.GetTableInfo(source.Name);
						}
						catch
						{
							// 메타데이터를 못 읽어도 결과는 보여준다(저장만 막힌다).
						}
					}

					return (queryResult, info);
				});

				if (isClosed)
				{
					return false;
				}

				if (result.TransactionWarning.Length > 0)
				{
					Common.Log($"{Header}: {result.TransactionWarning}", LogType.Warning);
				}

				if (result.HasError)
				{
					Common.Log(result.ErrorMessage, result.IsCancelled ? LogType.Warning : LogType.Error);
				}

				if (!result.HasTables)
				{
					if (!result.HasError)
					{
						Common.Log(result.RecordsAffected > 0 ? $"Run Complete ({result.RecordsAffected:N0} rows affected)" : "Run Complete (no results)", LogType.Success);
					}
					return false;
				}

				var table = result.Tables[0];

				// 새 행에서 NOT NULL 컬럼을 비워 둔 채 편집해도 그리드가 막히지 않게 한다(검사는 저장할 때 서버가 한다).
				foreach (DataColumn column in table.Columns)
				{
					column.AllowDBNull = true;
				}

				if (source != null && tableInfo is not { Exists: true })
				{
					reason = $"{source.Name.DisplayName}은(는) 이 데이터베이스의 테이블이 아닙니다(뷰나 함수의 결과는 저장할 수 없습니다).";
				}

				_tableInfo = tableInfo is { Exists: true } ? tableInfo : null;
				SaveUnavailableReason = _tableInfo == null ? reason : string.Empty;
				SelectTableName = _tableInfo?.ObjectName.DisplayName ?? string.Empty;
				CurrentTable = table;
				LastQuery = query;

				TableDataGrid.Columns.Clear();
				TableDataGrid.ItemsSource = table.DefaultView;
				TableDataGrid.FillSqlDataTable(table, _tableInfo);

				// 데이터그리드에 행 수 정보 업데이트
				UpdateDataRowCount(table.Rows.Count, query);
				RefreshConditionColumns();

				Common.Log($"{query}", LogType.Info);
				return !result.HasError;
			}
			catch (Exception ex)
			{
				if (!isClosed)
				{
					Common.Log(ex.Message, LogType.Error);
				}
				return false;
			}
			finally
			{
				running?.Dispose();
				running = null;
				SetBusy(false);
			}
		}

		/// <summary>
		/// 결과를 저장할 테이블. 테이블 하나를 읽는 단순 조회이고, 이 탭의 데이터베이스 테이블이어야 한다.
		/// 다른 DB(OtherDb.dbo.t, OtherDb..t)나 연결된 서버의 테이블을 조회한 결과를 이 탭 DB의 같은 이름 테이블에 저장하지 않게 한다.
		/// </summary>
		public static SqlTableReference? FindSaveTarget(string query, SqlManager manager, out string reason)
		{
			var source = SqlScript.FindEditableTable(query, out reason);
			if (source == null)
			{
				return null;
			}

			if (!string.IsNullOrEmpty(source.Server))
			{
				reason = $"다른 서버({source.Server})의 테이블을 조회한 결과는 저장할 수 없습니다.";
				return null;
			}

			if (!string.IsNullOrEmpty(source.Database) && !source.Database.Equals(manager.CurrentDatabase, StringComparison.OrdinalIgnoreCase))
			{
				reason = $"이 탭의 데이터베이스({manager.CurrentDatabase})가 아닌 {source.Database}의 테이블을 조회한 결과는 저장할 수 없습니다.";
				return null;
			}

			return source;
		}

		private void SetBusy(bool busy)
		{
			isBusy = busy;
			RunButton.IsEnabled = !busy;
			SaveButton.IsEnabled = !busy;
			TableDataGrid.IsEnabled = !busy;
		}

		/// <summary>
		/// 데이터그리드에 로딩된 행 수를 업데이트
		/// </summary>
		private void UpdateDataRowCount(int rowCount, string query)
		{
			var isLimited = rowCount >= TableQueryBuilder.DefaultRowLimit && query.Contains($"TOP ({TableQueryBuilder.DefaultRowLimit})", StringComparison.OrdinalIgnoreCase);
			RowCountText.Text = isLimited
				? $"총 {rowCount:N0}건 (상위 {TableQueryBuilder.DefaultRowLimit:N0}건만 조회 - 전체를 보려면 편집기에서 TOP을 지우고 Run)"
				: $"총 {rowCount:N0}건";
		}

		private async void RunButton_Click(object sender, RoutedEventArgs e)
		{
			string query;

			if (WhereCheckBox.IsChecked == true || OrderCheckBox.IsChecked == true)
			{
				var table = string.IsNullOrEmpty(SelectTableName) ? SqlObjectName.FromDisplayName(Header) : SqlObjectName.FromDisplayName(SelectTableName);
				query = TableQueryBuilder.Build(
					table,
					WhereCheckBox.IsChecked == true ? GetWhereConditions() : [],
					OrderCheckBox.IsChecked == true ? GetOrderConditions() : [],
					_tableInfo);
			}
			else
			{
				// 필터 없이 에디터에서 쿼리 사용
				query = WebView.CoreWebView2 != null ? await WebView.GetEditorText() : LastQuery;
			}

			await ExecuteQueryAsync(query);
		}

		private async void SaveButton_Click(object sender, RoutedEventArgs e)
		{
			await SaveAsync();
		}

		/// <summary>
		/// 그리드에서 바꾼 행을 저장하고, 성공하면 다시 조회한다.
		/// 저장이 끝나면 바로 행 상태를 확정한다. 예전에는 다시 조회가 실패하면(시간 초과 등) 행이 '추가됨'으로 남아
		/// Save를 한 번 더 누르면 같은 행이 또 들어갔다. 다시 조회하는 쿼리는 저장할 수 있다고 확인한 단순 SELECT다.
		/// </summary>
		public async Task<TableSaveResult?> SaveAsync()
		{
			if (isBusy)
			{
				return null;
			}

			// 셀을 편집하던 중에 Save를 누르면 그 값이 아직 DataRow에 들어가지 않은 상태다. 먼저 확정한다.
			TableDataGrid.CommitEdit(DataGridEditingUnit.Row, true);

			if (CurrentTable == null)
			{
				Common.Log("저장할 데이터가 없습니다.", LogType.Warning);
				return null;
			}

			if (_tableInfo == null)
			{
				Common.Log($"이 조회 결과는 저장할 수 없습니다. {SaveUnavailableReason}".TrimEnd(), LogType.Warning);
				return null;
			}

			var table = CurrentTable;
			var tableInfo = _tableInfo;
			var manager = Manager;

			SetBusy(true);
			TableSaveResult result;
			try
			{
				using var activity = Common.BeginActivity($"{Header} 저장");
				result = await Task.Run(() => manager.SaveTableChanges(tableInfo, table));
			}
			catch (Exception ex)
			{
				result = TableSaveResult.Fail(ex.Message);
			}
			finally
			{
				SetBusy(false);
			}

			if (!result.Success)
			{
				Common.Log(result.Message, LogType.Error);
				return result;
			}

			if (!result.HasChanges)
			{
				Common.Log("변경된 내용이 없습니다.", LogType.Info);
				return result;
			}

			// 서버에는 이미 반영됐다. 다시 조회가 실패해도 같은 변경을 다시 보내지 않게 행 상태를 확정한다.
			table.AcceptChanges();

			Common.Log("Affected, " + result.Message, LogType.Success);
			await ExecuteQueryAsync(LastQuery);
			return result;
		}

		private bool EnsureTableSelected()
		{
			if (!string.IsNullOrEmpty(SelectTableName))
			{
				return true;
			}

			Common.Log("테이블을 조회한 상태에서만 사용할 수 있습니다.", LogType.Warning);
			return false;
		}

		private void MergeButton_Click(object sender, RoutedEventArgs e)
		{
			if (!EnsureTableSelected())
			{
				return;
			}

			try
			{
				Common.SetClipboardText(Manager.GetMergeQuery(SelectTableName));
				Common.Log($"{SelectTableName} MERGE", LogType.Info);
			}
			catch (Exception ex)
			{
				Common.Log(ex.Message, LogType.Error);
			}
		}

		private void CreateButton_Click(object sender, RoutedEventArgs e)
		{
			if (!EnsureTableSelected())
			{
				return;
			}

			try
			{
				Common.SetClipboardText(Manager.GetCreateTableQuery(SelectTableName));
				Common.Log($"{SelectTableName} CREATE", LogType.Info);
			}
			catch (Exception ex)
			{
				Common.Log(ex.Message, LogType.Error);
			}
		}

		private void CopyButton_Click(object sender, RoutedEventArgs e)
		{
			if (!EnsureTableSelected())
			{
				return;
			}

			var destinationTableName = UserPrompt.AskName("Copy Data To", string.Empty)?.Trim();
			if (string.IsNullOrEmpty(destinationTableName))
			{
				return;
			}

			try
			{
				Common.SetClipboardText(Manager.GetCopyDataQuery(SelectTableName, destinationTableName));
				Common.Log($"{SelectTableName} -> {destinationTableName} COPY", LogType.Info);
			}
			catch (Exception ex)
			{
				Common.Log(ex.Message, LogType.Error);
			}
		}

		private void CopyStructureButton_Click(object sender, RoutedEventArgs e)
		{
			if (_tableInfo == null || string.IsNullOrEmpty(SelectTableName))
			{
				Common.Log("테이블 정보를 찾을 수 없습니다.", LogType.Warning);
				return;
			}

			Common.SetClipboardText(GenerateTableStructure(SelectTableName, _tableInfo));
			Common.Log($"{SelectTableName} TABLE STRUCTURE COPIED", LogType.Info);
		}

		/// <summary>
		/// 테이블 구조 정보 생성 (컬럼 정보, 타입, 키 정보 등)
		/// </summary>
		public static string GenerateTableStructure(string tableName, TableInfo tableInfo)
		{
			var sb = new StringBuilder();

			sb.AppendLine($"-- {tableName}");
			sb.AppendLine("-- 컬럼명\t\t데이터타입\t\tNull여부\t기본값\t키\t설명");
			sb.AppendLine(new string('-', 80));

			foreach (var column in tableInfo.Columns)
			{
				var nullable = column.IsNotNull ? "NOT NULL" : "NULL";
				var defaultValue = "-"; // Default 속성이 없으므로 하이픈으로 표시
				var key = column.IsKey ? "PK" : "-";
				var description = string.IsNullOrEmpty(column.Description) ? "-" : column.Description;

				sb.AppendLine($"{column.Name,-20}\t{column.ToTypeString(),-15}\t{nullable,-8}\t{defaultValue,-15}\t{key,-3}\t{description}");
			}

			sb.AppendLine();
			return sb.ToString();
		}

		private void WebView_KeyDown(object sender, KeyEventArgs e)
		{
			if (TabManager.IsCancelKey(e.Key, e.SystemKey, Keyboard.Modifiers))
			{
				e.Handled = true;
				if (CancelQuery())
				{
					Common.Log($"{Header}: 조회 취소를 요청했습니다.", LogType.Warning);
				}
				return;
			}

			switch (e.Key)
			{
				case Key.F5:
					e.Handled = true;
					RunButton_Click(sender, e);
					break;

				case Key.S when (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control:
					e.Handled = true;
					SaveButton_Click(sender, e);
					break;
			}
		}

		private async void EditButton_Click(object sender, RoutedEventArgs e)
		{
			if (!EnsureTableSelected())
			{
				return;
			}

			var view = new TableEditView()
			{
				Owner = Common.MainWindow,
				Manager = Manager,
				TableName = SelectTableName
			};
			view.ShowDialog();

			// 컬럼이 바뀌었을 수 있으므로 다시 조회한다.
			await ExecuteQueryAsync(LastQuery);
		}

		#region Where
		private void WhereCheckBox_Checked(object sender, RoutedEventArgs e)
		{
			WhereAddButton.IsEnabled = true;
			WherePanel.IsEnabled = true;

			if (wherePanels.Count == 0)
			{
				AddWherePanel();
			}
		}

		private void WhereCheckBox_Unchecked(object sender, RoutedEventArgs e)
		{
			WhereAddButton.IsEnabled = false;
			WherePanel.IsEnabled = false;
		}

		private StackPanel CreateWherePanel(int index)
		{
			var stackPanel = new StackPanel
			{
				Name = $"WherePanel_{index}",
				Orientation = Orientation.Horizontal,
				Margin = new Thickness(0, 5, 0, 0)
			};

			var columnComboBox = new ComboBox
			{
				Name = $"WhereColumnComboBox_{index}",
				Width = 120,
				Margin = new Thickness(0, 0, 5, 0)
			};
			PopulateColumnComboBox(columnComboBox, 0);

			var operatorButton = new Button
			{
				Name = $"WhereOperatorButton_{index}",
				Content = "=",
				Width = 32,
				Margin = new Thickness(0, 0, 5, 0)
			};
			operatorButton.Click += WhereOperatorButton_Click;

			var valueTextBox = new TextBox
			{
				Name = $"WhereValueTextBox_{index}",
				Width = 120,
				Margin = new Thickness(0, 0, 5, 0),
				ToolTip = "NULL을 입력하면 IS NULL / IS NOT NULL로 조회합니다."
			};

			var deleteButton = new Button
			{
				Name = $"WhereDeleteButton_{index}",
				Content = "-",
				Width = 32,
				Margin = new Thickness(0, 0, 5, 0),
				Visibility = index > 1 ? Visibility.Visible : Visibility.Hidden
			};
			deleteButton.Click += DeleteWherePanel_Click;
			stackPanel.Children.Add(deleteButton);

			var andOrButton = new Button
			{
				Name = $"WhereAndOrButton_{index}",
				Content = index > 1 ? "AND" : "WHERE",
				Width = 50,
				Margin = new Thickness(0, 0, 5, 0),
				Visibility = index > 1 ? Visibility.Visible : Visibility.Hidden
			};
			andOrButton.Click += WhereAndOrButton_Click;
			stackPanel.Children.Add(andOrButton);

			stackPanel.Children.Add(columnComboBox);
			stackPanel.Children.Add(operatorButton);
			stackPanel.Children.Add(valueTextBox);

			return stackPanel;
		}

		public void AddWherePanel()
		{
			var newPanel = CreateWherePanel(wherePanelCounter);
			wherePanels.Add(newPanel);

			WherePanel.Children.Add(newPanel);

			wherePanelCounter++;
		}

		private List<string> GetColumnNames() => _tableInfo?.Columns.Select(c => c.Name).ToList() ?? CurrentTable?.Columns.Cast<DataColumn>().Select(c => c.ColumnName).ToList() ?? [];

		/// <summary>
		/// 예전에는 테이블 정보를 읽기 전에 체크박스를 누르면 _tableInfo가 비어 있어 예외가 났다.
		/// </summary>
		private void PopulateColumnComboBox(ComboBox comboBox, int preferredIndex)
		{
			var columns = GetColumnNames();
			var previous = comboBox.SelectedItem as string;

			comboBox.ItemsSource = columns;
			if (columns.Count == 0)
			{
				return;
			}

			comboBox.SelectedIndex = previous != null && columns.Contains(previous) ? columns.IndexOf(previous) : Math.Clamp(preferredIndex, 0, columns.Count - 1);
		}

		/// <summary>
		/// 다시 조회해서 컬럼이 바뀌면 조건 패널의 컬럼 목록도 맞춘다.
		/// </summary>
		private void RefreshConditionColumns()
		{
			foreach (var comboBox in wherePanels.Concat(orderPanels).SelectMany(x => x.Children.OfType<ComboBox>()))
			{
				PopulateColumnComboBox(comboBox, 0);
			}
		}

		private List<WhereCondition> GetWhereConditions()
		{
			var conditions = new List<WhereCondition>();

			foreach (var panel in wherePanels)
			{
				var andOrButton = panel.Children.OfType<Button>().FirstOrDefault(b => b.Name.Contains("WhereAndOrButton"));
				var columnComboBox = panel.Children.OfType<ComboBox>().FirstOrDefault(cb => cb.Name.Contains("WhereColumnComboBox"));
				var operatorButton = panel.Children.OfType<Button>().FirstOrDefault(b => b.Name.Contains("WhereOperatorButton"));
				var valueTextBox = panel.Children.OfType<TextBox>().FirstOrDefault(tb => tb.Name.Contains("WhereValueTextBox"));

				if (columnComboBox?.SelectedItem != null)
				{
					// 빈 값일 경우 자동으로 '' 처리
					var value = valueTextBox?.Text;
					if (string.IsNullOrWhiteSpace(value))
					{
						value = "''";
					}

					conditions.Add(new WhereCondition
					{
						LogicalOperator = andOrButton?.Content.ToString() ?? "WHERE",
						Column = columnComboBox.SelectedItem.ToString() ?? string.Empty,
						Operator = operatorButton?.Content.ToString() ?? "=",
						Value = value
					});
				}
			}

			return conditions;
		}

		private void WhereAddButton_Click(object sender, RoutedEventArgs e)
		{
			AddWherePanel();
		}

		private void DeleteWherePanel_Click(object sender, RoutedEventArgs e)
		{
			if ((sender as Button)?.Parent is StackPanel panelToRemove)
			{
				WherePanel.Children.Remove(panelToRemove);
				wherePanels.Remove(panelToRemove);
			}
		}

		private void WhereAndOrButton_Click(object sender, RoutedEventArgs e)
		{
			if (sender is Button button)
			{
				button.Content = button.Content.ToString() == "AND" ? "OR" : "AND";
			}
		}

		private void WhereOperatorButton_Click(object sender, RoutedEventArgs e)
		{
			if (sender is Button button)
			{
				var operators = new[] { "=", "<>" };
				var currentIndex = Array.IndexOf(operators, button.Content.ToString());
				var nextIndex = (currentIndex + 1) % operators.Length;
				button.Content = operators[nextIndex];
			}
		}
		#endregion

		#region Order
		private void OrderCheckBox_Checked(object sender, RoutedEventArgs e)
		{
			OrderAddButton.IsEnabled = true;
			OrderPanel.IsEnabled = true;

			if (orderPanels.Count == 0)
			{
				AddOrderPanel();
			}
		}

		private void OrderCheckBox_Unchecked(object sender, RoutedEventArgs e)
		{
			OrderAddButton.IsEnabled = false;
			OrderPanel.IsEnabled = false;
		}

		private StackPanel CreateOrderPanel(int index)
		{
			var stackPanel = new StackPanel
			{
				Name = $"OrderPanel_{index}",
				Orientation = Orientation.Horizontal,
				Margin = new Thickness(0, 5, 0, 0)
			};

			var deleteButton = new Button
			{
				Name = $"OrderDeleteButton_{index}",
				Content = "-",
				Width = 32,
				Margin = new Thickness(0, 0, 5, 0),
				Visibility = index > 1 ? Visibility.Visible : Visibility.Hidden
			};
			deleteButton.Click += DeleteOrderPanel_Click;
			stackPanel.Children.Add(deleteButton);

			var columnComboBox = new ComboBox
			{
				Name = $"OrderColumnComboBox_{index}",
				Width = 120,
				Margin = new Thickness(0, 0, 5, 0)
			};
			PopulateColumnComboBox(columnComboBox, orderPanels.Count);

			var directionButton = new Button
			{
				Name = $"OrderDirectionButton_{index}",
				Content = "ASC",
				Width = 50,
				Margin = new Thickness(0, 0, 5, 0),
			};
			directionButton.Click += OrderDirectionButton_Click;

			stackPanel.Children.Add(columnComboBox);
			stackPanel.Children.Add(directionButton);

			return stackPanel;
		}

		public void AddOrderPanel()
		{
			var newPanel = CreateOrderPanel(orderPanelCounter);
			orderPanels.Add(newPanel);

			OrderPanel.Children.Add(newPanel);

			orderPanelCounter++;
		}

		private List<OrderCondition> GetOrderConditions()
		{
			var conditions = new List<OrderCondition>();

			foreach (var panel in orderPanels)
			{
				var columnComboBox = panel.Children.OfType<ComboBox>().FirstOrDefault(cb => cb.Name.Contains("OrderColumnComboBox"));
				var directionButton = panel.Children.OfType<Button>().FirstOrDefault(b => b.Name.Contains("OrderDirectionButton"));

				if (columnComboBox?.SelectedItem != null)
				{
					conditions.Add(new OrderCondition
					{
						Column = columnComboBox.SelectedItem.ToString() ?? string.Empty,
						Direction = directionButton?.Content.ToString() ?? "ASC",
					});
				}
			}

			return conditions;
		}

		private void OrderAddButton_Click(object sender, RoutedEventArgs e)
		{
			AddOrderPanel();
		}

		private void DeleteOrderPanel_Click(object sender, RoutedEventArgs e)
		{
			if ((sender as Button)?.Parent is StackPanel panelToRemove)
			{
				OrderPanel.Children.Remove(panelToRemove);
				orderPanels.Remove(panelToRemove);
			}
		}

		private void OrderDirectionButton_Click(object sender, RoutedEventArgs e)
		{
			if (sender is Button button)
			{
				button.Content = button.Content.ToString() == "ASC" ? "DESC" : "ASC";
			}
		}
		#endregion
	}
}
