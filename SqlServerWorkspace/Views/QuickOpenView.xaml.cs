using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SqlServerWorkspace.Views
{
	/// <summary>
	/// QuickOpenView.xaml에 대한 상호 작용 논리
	/// </summary>
	public partial class QuickOpenView : Window
	{
		public TreeNode? CurrentDatabaseNode { get; set; }
		public TreeNode? SelectedNode { get; private set; }

		/// <summary>
		/// 목록에 보여 줄 최대 개수. 개체가 수만 개인 DB에서 글자를 칠 때마다 전부를 목록에 다시 넣어 입력이 끊겼다.
		/// 찾는 이름은 몇 글자만 더 치면 좁혀진다.
		/// </summary>
		public const int MaxResults = 500;

		/// <summary>
		/// 이보다 개체가 많으면 입력이 잠시 멈춘 뒤에 거른다(빠르게 칠 때 글자마다 거르지 않게).
		/// </summary>
		private const int DebounceThreshold = 5000;

		private List<TreeNode> _allNodes = [];
		private readonly DispatcherTimer filterTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };

		/// <summary>
		/// 같은 캐시 항목(연결+DB의 이름 목록)이면 노드를 다시 만들지 않는다. 캐시가 바뀌면(새로고침) 새 목록이 된다.
		/// </summary>
		private static readonly ConditionalWeakTable<ObjectNames, List<TreeNode>> nodeCache = new();

		public QuickOpenView()
		{
			InitializeComponent();
			PreviewKeyDown += QuickOpenView_PreviewKeyDown;
			filterTimer.Tick += (_, _) =>
			{
				filterTimer.Stop();
				ApplyFilter();
			};
		}

		private async void Window_Loaded(object sender, RoutedEventArgs e)
		{
			FilterTextBox.Focus();
			await LoadNodesAsync();
		}

		/// <summary>
		/// 현재 DB의 개체 목록을 읽는다. 목록은 트리와 같은 캐시(연결+DB 단위)를 쓰므로 트리를 새로고침하면 같이 갱신된다.
		/// 예전에는 별도 캐시를 DB 이름만으로 구분해서, 다른 서버의 같은 이름 DB 목록이 섞여 나오고(열면 엉뚱한 서버로 접속)
		/// 한 번 읽은 목록이 앱을 다시 켤 때까지 갱신되지 않았다.
		/// </summary>
		public async Task LoadNodesAsync()
		{
			if (CurrentDatabaseNode == null)
			{
				Title = "Quick Open - 트리에서 데이터베이스를 먼저 선택하세요";
				return;
			}

			var connection = ResourceManager.GetSqlManager(CurrentDatabaseNode);
			if (connection == null)
			{
				return;
			}

			var database = CurrentDatabaseNode.GetDatabaseName();
			var manager = connection.ForDatabase(database);
			Title = $"Quick Open - {connection.DisplayName} / {database}";

			try
			{
				var objectNames = await Task.Run(() => Cache.GetObjectNames(manager));
				_allNodes = nodeCache.GetValue(objectNames, names => BuildNodes(connection.Id, database, names));
			}
			catch (Exception ex)
			{
				_allNodes = [];
				Common.Log($"Quick Open 목록을 읽지 못했습니다: {ex.Message}", LogType.Error);
			}

			ApplyFilter();
		}

		/// <summary>
		/// 트리와 같은 경로({id}/{db}/{Table|View|Function|Procedure}/{name})의 노드를 만든다.
		/// 경로만으로 연결과 DB가 정해지므로 열 때 다른 DB로 새지 않는다.
		/// </summary>
		public static List<TreeNode> BuildNodes(string connectionId, string database, ObjectNames objectNames)
		{
			var nodes = new List<TreeNode>();

			void Add(IEnumerable<string> names, TreeNodeType type)
			{
				var parentPath = TreePath.ForTitle(connectionId, database, TreeViewManager.GetTitle(type));
				nodes.AddRange(names.Select(x => TreeViewManager.CreateObjectNode(parentPath, x, type)));
			}

			Add(objectNames.Tables, TreeNodeType.TableNode);
			Add(objectNames.Views, TreeNodeType.ViewNode);
			Add(objectNames.Functions, TreeNodeType.FunctionNode);
			Add(objectNames.Procedures, TreeNodeType.ProcedureNode);

			return nodes;
		}

		/// <summary>
		/// 이름에 필터 문자열이 들어간 항목. 앞부분이 일치하는 항목을 먼저 보여준다(각각 원래 순서). 최대 limit개.
		/// </summary>
		public static List<TreeNode> Filter(IReadOnlyList<TreeNode> nodes, string filterText, int limit = int.MaxValue)
		{
			var filter = filterText?.Trim() ?? string.Empty;
			if (filter.Length == 0)
			{
				return nodes.Take(limit).ToList();
			}

			var starts = new List<TreeNode>();
			var contains = new List<TreeNode>();
			foreach (var node in nodes)
			{
				var at = node.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
				if (at == 0)
				{
					starts.Add(node);
					if (starts.Count >= limit)
					{
						break;
					}
				}
				else if (at > 0 && contains.Count < limit)
				{
					contains.Add(node);
				}
			}

			return starts.Concat(contains).Take(limit).ToList();
		}

		private void FilterTextBox_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Down)
			{
				if (ItemListBox.Items.Count > 0)
				{
					ItemListBox.Focus();
					ItemListBox.SelectedIndex = 0;
				}
				e.Handled = true;
			}
			else if (e.Key == Key.Enter)
			{
				if (ItemListBox.SelectedItem != null)
				{
					OpenSelectedItem();
				}
				e.Handled = true;
			}
		}

		/// <summary>
		/// 지금 입력으로 바로 거른다(입력 대기 중인 거르기도 취소한다).
		/// </summary>
		public void ApplyFilter()
		{
			filterTimer.Stop();

			var filtered = Filter(_allNodes, FilterTextBox.Text, MaxResults + 1);
			var hasMore = filtered.Count > MaxResults;
			if (hasMore)
			{
				filtered.RemoveAt(filtered.Count - 1);
			}

			ItemListBox.ItemsSource = filtered;

			// 필터 후 자동으로 첫 번째 항목 선택 (UX 향상)
			ItemListBox.SelectedIndex = ItemListBox.Items.Count > 0 ? 0 : -1;

			CountTextBlock.Text = _allNodes.Count == 0
				? string.Empty
				: hasMore
					? $"앞 {MaxResults:N0}개만 표시 · 전체 {_allNodes.Count:N0}개 (더 입력해 좁히세요)"
					: $"{filtered.Count:N0}개 · 전체 {_allNodes.Count:N0}개";
		}

		private void ItemListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (ItemListBox.SelectedItem != null)
			{
				ItemListBox.ScrollIntoView(ItemListBox.SelectedItem);
			}
		}

		private void ItemListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
		{
			OpenSelectedItem();
		}

		private void OpenSelectedItem()
		{
			if (ItemListBox.SelectedItem is TreeNode selectedNode)
			{
				SelectedNode = selectedNode;
				DialogResult = true;
				Close();
			}
		}

		private void QuickOpenView_PreviewKeyDown(object sender, KeyEventArgs e)
		{
			// 입력 직후 거르기가 아직 대기 중이면 지금 거른다. 안 그러면 빠르게 치고 Enter를 누를 때 직전 목록의 첫 항목이 열린다.
			if (filterTimer.IsEnabled && e.Key is Key.Enter or Key.Down or Key.Up)
			{
				ApplyFilter();
			}

			if (e.Key == Key.Escape)
			{
				if (!string.IsNullOrEmpty(FilterTextBox.Text))
				{
					// 첫 번째 ESC: 필터 초기화
					FilterTextBox.Clear();
					FilterTextBox.Focus();
				}
				else
				{
					// 두 번째 ESC: 창 닫기
					DialogResult = false;
					Close();
				}

				e.Handled = true;
				return;
			}

			// Enter 키 통합 처리 (어디서 누르든 선택된 항목 열기)
			if (e.Key == Key.Enter)
			{
				if (ItemListBox.SelectedItem != null)
				{
					OpenSelectedItem();
					e.Handled = true;
				}
				return;
			}

			// 방향키 처리 (필요한 경우에만)
			if (e.Key == Key.Down)
			{
				if (FilterTextBox.IsFocused && ItemListBox.Items.Count > 0)
				{
					ItemListBox.Focus();
					ItemListBox.SelectedIndex = 0;
					e.Handled = true;
				}
				else if (ItemListBox.IsKeyboardFocusWithin &&
						 ItemListBox.SelectedIndex == ItemListBox.Items.Count - 1)
				{
					// 마지막 항목에서 아래 → 텍스트박스로 이동
					FilterTextBox.Focus();
					FilterTextBox.SelectAll();
					e.Handled = true;
				}
			}
			else if (e.Key == Key.Up)
			{
				if (FilterTextBox.IsFocused && ItemListBox.Items.Count > 0)
				{
					ItemListBox.Focus();
					ItemListBox.SelectedIndex = ItemListBox.Items.Count - 1;
					e.Handled = true;
				}
			}
		}

		private void FilterTextBox_TextChanged(object sender, TextChangedEventArgs e)
		{
			if (_allNodes.Count > DebounceThreshold)
			{
				filterTimer.Stop();
				filterTimer.Start();
				return;
			}

			ApplyFilter();
		}

		private void ItemListBox_PreviewKeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Enter && ItemListBox.SelectedItem != null)
			{
				OpenSelectedItem();
				e.Handled = true;
			}
		}
	}
}
