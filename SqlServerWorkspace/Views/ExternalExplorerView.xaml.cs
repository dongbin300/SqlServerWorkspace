using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;

using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SqlServerWorkspace.Views
{
	/// <summary>
	/// ExternalExplorerView.xaml에 대한 상호 작용 논리
	/// </summary>
	public partial class ExternalExplorerView : Window
	{
		/// <summary>
		/// 탭을 열 문서 창. 정하지 않았거나 레이아웃에서 떨어져 나갔으면(창을 나누고 비운 경우) 주 창의 지금 문서 창을 쓴다.
		/// </summary>
		public LayoutDocumentPane? EntryDocumentPane { get; set; }

		private LayoutDocumentPane? DocumentPane => EntryDocumentPane is { Root: not null } pane
			? pane
			: (Owner as MainWindow ?? Common.MainWindow as MainWindow)?.DocumentPane ?? EntryDocumentPane;

		List<string> fileList = [];
		List<string> procedureList = [];
		List<string> tableList = [];

		/// <summary>
		/// 콤보박스 표시용. 연결 Id(무작위 접미사)가 아니라 서버 이름을 보여준다.
		/// </summary>
		private sealed record ServerItem(SqlManager Connection)
		{
			public override string ToString() => Connection.DisplayName;
		}

		public ExternalExplorerView()
		{
			InitializeComponent();
		}

		private void Window_Loaded(object sender, RoutedEventArgs e)
		{
			SearchDirectoryTextBox.Text = ResourceManager.Settings.ExternalExplorerSearchDirectory;
			SearchFilePatternTextBox.Text = ResourceManager.Settings.ExternalExplorerSearchFilePattern;
			SearchProcedurePatternTextBox.Text = ResourceManager.Settings.ExternalExplorerSearchProcedurePattern;

			// 예전에는 트리의 최상위 컨테이너(시각 트리)에서 이름을 읽어, 가상화로 안 보이는 서버가 빠지거나
			// Windows 인증 연결(최상위가 DB 노드)은 서버로 찾을 수 없었다.
			ServerComboBox.ItemsSource = ResourceManager.Connections.Select(x => new ServerItem(x)).ToList();

			if (ServerComboBox.Items.Count > 0)
			{
				ServerComboBox.SelectedIndex = 0;
			}
		}

		private void ServerComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (ServerComboBox.SelectedItem is not ServerItem { Connection: var connection })
			{
				DatabaseComboBox.ItemsSource = null;
				return;
			}

			// 트리에 이미 읽혀 있는 DB 목록, 없으면 연결 설정의 DB 목록.
			var databases = connection.Nodes
				.SelectMany(x => x.Children)
				.Where(x => x.Type == TreeNodeType.DatabaseNode)
				.Select(x => x.Name)
				.ToList();

			if (databases.Count == 0)
			{
				databases = connection.GetConfiguredDatabases().ToList();
			}

			DatabaseComboBox.ItemsSource = databases;
			DatabaseComboBox.SelectedIndex = databases.Count > 0 ? 0 : -1;
		}

		/// <summary>
		/// 선택한 서버와 DB로 접속하는 연결. 예전에는 DB를 고를 수 없어 트리에서 마지막으로 누른 DB로 조회했다.
		/// </summary>
		private (SqlManager Connection, string Database)? GetSelectedTarget()
		{
			if (ServerComboBox.SelectedItem is not ServerItem { Connection: var connection } || DatabaseComboBox.SelectedItem is not string database)
			{
				Common.Log("External Explorer: 서버와 데이터베이스를 선택하세요.", LogType.Warning);
				return null;
			}

			return (connection, database);
		}

		private void SearchButton_Click(object sender, RoutedEventArgs e)
		{
			var searchDirectory = SearchDirectoryTextBox.Text.Trim();
			var searchFilePattern = string.IsNullOrWhiteSpace(SearchFilePatternTextBox.Text) ? "*" : SearchFilePatternTextBox.Text.Trim();
			var searchProcedurePattern = SearchProcedurePatternTextBox.Text;

			ResourceManager.Settings.ExternalExplorerSearchDirectory = searchDirectory;
			ResourceManager.Settings.ExternalExplorerSearchFilePattern = SearchFilePatternTextBox.Text;
			ResourceManager.Settings.ExternalExplorerSearchProcedurePattern = searchProcedurePattern;
			ResourceManager.SaveSettings();

			FileListBox.ItemsSource = null;
			ProcedureListBox.ItemsSource = null;
			TableListBox.ItemsSource = null;

			if (!Directory.Exists(searchDirectory))
			{
				Common.Log($"External Explorer: 폴더가 없습니다 - {searchDirectory}", LogType.Warning);
				return;
			}

			try
			{
				fileList = Directory.GetFiles(searchDirectory, searchFilePattern, SearchOption.AllDirectories).Select(x => Path.GetRelativePath(searchDirectory, x)).ToList();
				FileListBox.ItemsSource = fileList;
			}
			catch (Exception ex)
			{
				Common.Log($"External Explorer: 파일을 찾지 못했습니다 - {ex.Message}", LogType.Error);
			}
		}

		private void FileListFilterTextBox_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Enter)
			{
				FileListBox.ItemsSource = FilterList(fileList, FileListFilterTextBox.Text);
			}
		}

		private void ProcedureListFilterTextBox_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Enter)
			{
				ProcedureListBox.ItemsSource = FilterList(procedureList, ProcedureListFilterTextBox.Text);
			}
		}

		private void TableListFilterTextBox_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Enter)
			{
				TableListBox.ItemsSource = FilterList(tableList, TableListFilterTextBox.Text);
			}
		}

		public static List<string> FilterList(List<string> items, string keyword)
		{
			return string.IsNullOrEmpty(keyword) ? items : items.Where(x => x.Contains(keyword, StringComparison.OrdinalIgnoreCase)).ToList();
		}

		/// <summary>
		/// 소스 파일에서 "패턴"으로 감싼 프로시저 이름을 찾는다. 패턴의 *는 임의의 문자열이다.
		/// </summary>
		public static HashSet<string> SearchKeywords(string text, string keyword)
		{
			HashSet<string> results = [];

			if (string.IsNullOrEmpty(keyword))
			{
				return results;
			}

			// 예전에는 .*가 탐욕적이라 한 줄에 여러 개가 있으면 첫 따옴표부터 마지막 따옴표까지 한 덩어리로 잡혔다.
			string regexPattern = Regex.Escape(keyword).Replace("\\*", "[^\"\\r\\n]*");
			string fullPattern = $"\"({regexPattern})\"";

			var regex = new Regex(fullPattern);
			foreach (Match match in regex.Matches(text))
			{
				if (match.Groups.Count > 1)
				{
					results.Add(match.Groups[1].Value);
				}
			}

			return results;
		}

		public static HashSet<string> GetReferencedTables(string spText)
		{
			var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var pattern = @"\b(?:FROM|JOIN|INTO|UPDATE|DELETE FROM)\s+([^,\s;(]+)";
			var matches = Regex.Matches(SqlScript.StripComments(spText ?? string.Empty), pattern, RegexOptions.IgnoreCase);

			foreach (Match match in matches)
			{
				if (!match.Groups[1].Success) continue;

				var name = SqlObjectName.Parse(match.Groups[1].Value.Trim());
				if (string.IsNullOrEmpty(name.Name) || name.Name.StartsWith('@') || name.Name.StartsWith('#'))
				{
					// 테이블 변수와 임시 테이블은 열 수 없다.
					continue;
				}

				tables.Add(name.WithDefaultSchema().DisplayName);
			}

			return tables;
		}

		private void FileListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (e.AddedItems.Count == 0 || e.AddedItems[0]?.ToString() is not { Length: > 0 } selectedFileName)
			{
				return;
			}

			try
			{
				var filePath = Path.Combine(SearchDirectoryTextBox.Text.Trim(), selectedFileName);
				var text = File.ReadAllText(filePath);

				procedureList = [.. SearchKeywords(text, SearchProcedurePatternTextBox.Text)];
				ProcedureListBox.ItemsSource = procedureList;
			}
			catch (Exception ex)
			{
				Common.Log($"External Explorer: 파일을 읽지 못했습니다 - {ex.Message}", LogType.Error);
			}
		}

		private async void ProcedureListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (e.AddedItems.Count == 0 || e.AddedItems[0]?.ToString() is not { Length: > 0 } selectedProcedureName)
			{
				return;
			}

			if (GetSelectedTarget() is not (var connection, var database))
			{
				return;
			}

			try
			{
				var manager = connection.ForDatabase(database);
				var procedureText = await Task.Run(() => manager.GetObjectDefinition(SqlObjectName.Parse(selectedProcedureName)));
				tableList = [.. GetReferencedTables(procedureText)];
				TableListBox.ItemsSource = tableList;
			}
			catch (Exception ex)
			{
				Common.Log($"External Explorer: {ex.Message}", LogType.Error);
			}
		}

		private async void ProcedureListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
		{
			// 빈 곳을 더블클릭하면 SelectedItem이 null이라 예전에는 NullReferenceException이 났다.
			if (ProcedureListBox.SelectedItem?.ToString() is not { Length: > 0 } selectedProcedure || GetSelectedTarget() is not (var connection, var database) || DocumentPane is not { } documentPane)
			{
				return;
			}

			await documentPane.OpenObjectTabAsync(connection, database, SqlObjectName.Parse(selectedProcedure).WithDefaultSchema().DisplayName, TreeNodeType.ProcedureNode);
		}

		private async void TableListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
		{
			if (TableListBox.SelectedItem?.ToString() is not { Length: > 0 } selectedTable || GetSelectedTarget() is not (var connection, var database) || DocumentPane is not { } documentPane)
			{
				return;
			}

			await documentPane.OpenObjectTabAsync(connection, database, selectedTable, TreeNodeType.TableNode);
		}
	}
}
