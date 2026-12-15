using AvalonDock.Layout;

using Microsoft.Web.WebView2.Wpf;

using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Extensions;
using SqlServerWorkspace.Views;
using SqlServerWorkspace.Views.Controls;

using System.ComponentModel;
using System.Drawing;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SqlServerWorkspace
{
	/// <summary>
	/// Interaction logic for MainWindow.xaml
	/// </summary>
	public partial class MainWindow : Window
	{
		private readonly DispatcherTimer SaveSettingsTimer = new();
		private readonly List<string> FilterKeywords = [];

		public IReadOnlyList<string> Keywords => FilterKeywords;

		/// <summary>
		/// 마지막으로 선택한 노드가 속한 DB 노드. Quick Open이 어느 DB의 목록을 보여줄지 정한다.
		/// 예전에는 DB 노드를 직접 클릭해야만 정해져서, 하위 노드만 눌렀다면 Quick Open이 비어 있었다.
		/// </summary>
		public TreeNode? CurrentDatabaseNode { get; private set; }

		public MainWindow()
		{
			InitializeComponent();

			// 버전 정보를 가져와서 창 제목에 추가
			var version = Assembly.GetExecutingAssembly().GetName().Version;
			Title = $"SQL Server Workspace v{version}";

			// ItemsSource는 여기서 한 번만 지정한다. 갱신 때마다 다시 넣으면 컨테이너가 전부 재생성된다.
			DatabaseTreeView.ItemsSource = ResourceManager.RootNodes;

			ResourceManager.Init();
			RestoreWindowPosition();

			Refresh();

			DataContext = this;

			// 시작 도중 발생한 오류는 로그 패널이 준비된 뒤에 출력한다.
			foreach (var loadError in ResourceManager.LoadErrors)
			{
				Common.Log(loadError, LogType.Error);
			}
			ResourceManager.LoadErrors.Clear();

			// 탭을 닫아도 WebView2를 정리하지 않으면 브라우저 프로세스가 계속 쌓인다.
			MainDockingManager.DocumentClosed += MainDockingManager_DocumentClosed;
			MainDockingManager.ActiveContentChanged += (_, _) => UpdateStatusBarTarget();
			activityTimer.Tick += (_, _) => UpdateStatusBar();

			SaveSettingsTimer.Interval = TimeSpan.FromSeconds(3);
			SaveSettingsTimer.Tick += SaveSettingsTimer_Tick;
			SaveSettingsTimer.Start();
		}

		/// <summary>
		/// 저장된 창 위치를 되살린다. 보조 모니터에 있던 창도 그대로 복원하도록 가상 화면(모든 모니터) 기준으로 확인한다.
		/// 예전에는 주 모니터 기준으로만 확인해 보조 모니터 위치가 매번 가운데로 돌아왔다.
		/// </summary>
		private void RestoreWindowPosition()
		{
			var windowPosition = ResourceManager.Settings.WindowPosition;
			if (windowPosition.Width <= 0 || windowPosition.Height <= 0)
			{
				return;
			}

			var finalWidth = Math.Max(windowPosition.Width, 800);
			var finalHeight = Math.Max(windowPosition.Height, 600);

			var virtualLeft = SystemParameters.VirtualScreenLeft;
			var virtualTop = SystemParameters.VirtualScreenTop;
			var virtualRight = virtualLeft + SystemParameters.VirtualScreenWidth;
			var virtualBottom = virtualTop + SystemParameters.VirtualScreenHeight;

			double restoredLeft = windowPosition.X;
			double restoredTop = windowPosition.Y;

			// 화면 범위를 벗어나면 주 모니터 가운데로 옮긴다.
			if (restoredLeft < virtualLeft || restoredLeft + finalWidth > virtualRight || restoredTop < virtualTop || restoredTop + finalHeight > virtualBottom)
			{
				restoredLeft = Math.Max(0, (SystemParameters.PrimaryScreenWidth - finalWidth) / 2);
				restoredTop = Math.Max(0, (SystemParameters.PrimaryScreenHeight - finalHeight) / 2);
			}

			Left = restoredLeft;
			Top = restoredTop;
			Width = finalWidth;
			Height = finalHeight;

			// 창 상태 복원(최소화 상태는 복원하지 않음)
			if (Enum.TryParse<WindowState>(ResourceManager.Settings.WindowState, out var savedState))
			{
				WindowState = savedState == WindowState.Minimized ? WindowState.Normal : savedState;
			}
		}

		private void MainDockingManager_DocumentClosed(object? sender, AvalonDock.DocumentClosedEventArgs e)
		{
			switch (e.Document?.Content)
			{
				case WebView2 webView:
					// 초기화 중에 닫으면 기다리던 작업을 끝내고, 뒤이어 나는 오류를 로그에 남기지 않는다.
					(webView.Tag as EditorTabContext)?.MarkClosed();
					webView.Dispose();
					break;

				case TableViewControl tableViewControl:
					tableViewControl.Close();
					break;

				default:
					break;
			}
		}

		/// <summary>
		/// 트리 표시 상태를 갱신한다.
		/// ItemsSource는 생성자에서 한 번만 지정하고, 여기서는 노드의 표시 여부(IsVisible)를 제자리에서 바꾼 뒤
		/// 키워드가 있으면 각 자식 목록의 컬렉션 뷰를 걸러 숨긴 노드를 목록에서 뺀다.
		/// 예전에는 TreeViewItem의 Visibility만 바꿔서, 수만 개 중 몇 개만 남는 키워드를 넣으면 가상화 패널이 화면을 채우려고
		/// 숨긴(높이 0) 항목의 컨테이너를 전부 만들었다. 프로시저 4만 개를 펼친 상태에서 필터 한 번에 수십 초 동안 창이 멈췄다.
		/// </summary>
		public void Refresh()
		{
			var isFiltering = FilterKeywords.Count > 0;
			foreach (var node in ResourceManager.RootNodes)
			{
				node.ApplyFilter(FilterKeywords);
			}

			// 최상위(서버 노드)는 골격이라 항상 보인다. 그 아래 목록만 거른다.
			if (isFiltering || wasFiltering)
			{
				foreach (var node in ResourceManager.RootNodes)
				{
					UpdateChildFilter(node, isFiltering);
				}
			}
			wasFiltering = isFiltering;
		}

		private bool wasFiltering;

		private static readonly Predicate<object> IsVisibleNode = x => x is TreeNode { IsVisible: true };

		private static void UpdateChildFilter(TreeNode node, bool isFiltering)
		{
			if (node.Children.Count == 0)
			{
				return;
			}

			var view = CollectionViewSource.GetDefaultView(node.Children);
			if (isFiltering)
			{
				if (view.Filter == null)
				{
					view.Filter = IsVisibleNode;
				}
				else
				{
					view.Refresh();
				}
			}
			else if (view.Filter != null)
			{
				view.Filter = null;
			}

			foreach (var child in node.Children)
			{
				UpdateChildFilter(child, isFiltering);
			}
		}

		private void SaveSettingsTimer_Tick(object? sender, EventArgs e)
		{
			SaveWindowSettings();
		}

		private void SaveWindowSettings()
		{
			// 최소화 상태에서는 Left/Top이 화면 밖 좌표(-32000)가 되므로 위치를 남기지 않는다.
			// 최대화 상태에서는 복원했을 때의 크기(RestoreBounds)를 남긴다.
			if (WindowState != WindowState.Minimized)
			{
				var bounds = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, Width, Height);
				if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
				{
					ResourceManager.Settings.WindowPosition = new Rectangle((int)bounds.Left, (int)bounds.Top, (int)bounds.Width, (int)bounds.Height);
				}
				ResourceManager.Settings.WindowState = WindowState.ToString();
			}

			ResourceManager.SaveSettings();
		}

		private void Window_Closing(object? sender, CancelEventArgs e)
		{
			// 3초 주기 저장 사이에 바꾼 창 위치를 잃지 않게 닫을 때 한 번 더 저장한다.
			SaveSettingsTimer.Stop();
			SaveWindowSettings();
		}

		#region DATABASE TREEVIEW
		/// <summary>
		/// 키워드를 추가한다. ";"로 여러 개를 한 번에 넣을 수 있다.
		/// </summary>
		public void AddKeyword(string text)
		{
			var isChanged = false;
			foreach (var keyword in (text ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (FilterKeywords.Contains(keyword, StringComparer.OrdinalIgnoreCase))
				{
					continue;
				}

				FilterKeywords.Add(keyword);
				CreateKeywordCard(keyword);
				isChanged = true;
			}

			if (isChanged)
			{
				Refresh();
			}
		}

		public void RemoveKeyword(string keyword)
		{
			FilterKeywords.Remove(keyword);
			RemoveKeywordCard(keyword);
			Refresh();
		}

		/// <summary>
		/// 키워드 카드(흐린 보라 바탕의 알약 모양, 누르면 필터에서 뺀다).
		/// 예전에는 밝은 보라 바탕에 흰 글자라 잘 읽히지 않았고, 앱 전체 TextBlock 스타일(높이 20)을 그대로 받아 글자가 위로 붙어 보였다.
		/// </summary>
		private void CreateKeywordCard(string keyword)
		{
			var panel = new StackPanel { Orientation = Orientation.Horizontal };
			panel.Children.Add(new TextBlock
			{
				Text = keyword,
				Foreground = (System.Windows.Media.Brush)FindResource("DarkForeground"),
				FontSize = 12,
				Height = double.NaN,
				VerticalAlignment = VerticalAlignment.Center
			});
			panel.Children.Add(new TextBlock
			{
				Text = "×",
				Foreground = (System.Windows.Media.Brush)FindResource("MutedForeground"),
				FontSize = 13,
				Height = double.NaN,
				Margin = new Thickness(6, 0, 0, 0),
				VerticalAlignment = VerticalAlignment.Center
			});

			var border = new Border
			{
				Background = (System.Windows.Media.Brush)FindResource("AccentSoftBackground"),
				BorderBrush = (System.Windows.Media.Brush)FindResource("SswColor2"),
				BorderThickness = new Thickness(1),
				CornerRadius = new CornerRadius(10),
				Margin = new Thickness(2),
				Padding = new Thickness(9, 1, 7, 2),
				Cursor = Cursors.Hand,
				Tag = keyword,
				ToolTip = "클릭하면 필터에서 뺀다",
				Child = panel
			};
			border.MouseLeftButtonDown += KeywordCard_MouseLeftButtonDown;

			KeywordCardsPanel.Children.Add(border);
		}

		private void RemoveKeywordCard(string keyword)
		{
			var cardToRemove = KeywordCardsPanel.Children
				.OfType<Border>()
				.FirstOrDefault(b => b.Tag?.ToString() == keyword);

			if (cardToRemove != null)
			{
				KeywordCardsPanel.Children.Remove(cardToRemove);
			}
		}

		private void KeywordCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
		{
			if (sender is Border border && border.Tag is string keyword)
			{
				RemoveKeyword(keyword);
			}
		}

		private void DatabaseTreeViewFilterTextBox_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Enter)
			{
				var keyword = DatabaseTreeViewFilterTextBox.Text.Trim();
				if (!string.IsNullOrEmpty(keyword))
				{
					AddKeyword(keyword);
					DatabaseTreeViewFilterTextBox.Text = "";
				}
			}
		}

		private async void TreeItemBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
		{
			if (sender is not Border border || border.TemplatedParent is not TreeViewItem item)
			{
				return;
			}

			if (item.DataContext is not TreeNode node)
			{
				return;
			}

			e.Handled = true;

			// 클릭한 노드를 선택 상태로 만들어야 트리 단축키(F2, Del, Ctrl+D ...)가 이 노드를 대상으로 동작한다.
			item.IsSelected = true;
			item.Focus();

			// 더블클릭의 두 번째 클릭은 무시한다. 예전에는 두 번 토글돼 펼쳤다가 곧바로 접혀서
			// 더블클릭하는 사용자에게는 "눌러도 안 열리는" 노드로 보였다.
			if (e.ClickCount > 1)
			{
				return;
			}

			await ActivateNodeAsync(node);
		}

		/// <summary>
		/// 노드 클릭/Enter 동작. 개체는 탭을 열고, 골격 노드는 펼치거나 접는다(처음이면 서버에서 읽는다).
		/// </summary>
		public async Task ActivateNodeAsync(TreeNode node)
		{
			try
			{
				switch (node.Type)
				{
					case TreeNodeType.TableNode:
					case TreeNodeType.ViewNode:
					case TreeNodeType.FunctionNode:
						await DocumentPane.OpenTabAsync(node);
						break;

					case TreeNodeType.ProcedureNode:
						{
							// 에디터(Monaco) 로딩을 기다리지 않고 참조 목록부터 펼친다.
							var openTask = DocumentPane.OpenTabAsync(node);
							await TreeViewManager.ToggleAsync(node);
							await openTask;
						}
						break;

					case TreeNodeType.ServerNode:
					case TreeNodeType.DatabaseNode:
					case TreeNodeType.TableTitleNode:
					case TreeNodeType.ViewTitleNode:
					case TreeNodeType.FunctionTitleNode:
					case TreeNodeType.ProcedureTitleNode:
						await TreeViewManager.ToggleAsync(node);
						break;

					default:
						break;
				}
			}
			catch (Exception ex)
			{
				Common.Log(ex.Message, LogType.Error);
			}
		}

		/// <summary>
		/// 화살표를 누르거나 키보드로 펼쳤을 때, 아직 읽지 않은 노드면 서버에서 읽는다.
		/// </summary>
		private async void DatabaseTreeView_Expanded(object sender, RoutedEventArgs e)
		{
			if (e.OriginalSource is not TreeViewItem { DataContext: TreeNode node })
			{
				return;
			}

			if (node.IsLazy && !node.IsLoaded && !node.IsLoading)
			{
				await TreeViewManager.ExpandAsync(node);
			}
		}

		private void DatabaseTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
		{
			if (e.NewValue is not TreeNode node)
			{
				return;
			}

			SetSelectedNode(node);

			var database = node.GetDatabaseName();
			if (!string.IsNullOrEmpty(database))
			{
				CurrentDatabaseNode = ResourceManager.FindNode(TreePath.ForDatabase(node.ConnectionId, database)) ?? CurrentDatabaseNode;
			}
		}

		/// <summary>
		/// 노드를 선택하고 화면에 보이게 한다. 가상화로 아직 만들어지지 않은 항목도 경로를 따라 내려가며 만든다.
		/// </summary>
		public void SelectNode(TreeNode node)
		{
			// 조상 노드를 펼친다.
			var ancestors = new List<TreeNode>();
			var parentPath = node.ParentPath;
			while (!string.IsNullOrEmpty(parentPath))
			{
				var parent = ResourceManager.FindNode(parentPath);
				if (parent == null)
				{
					break;
				}
				ancestors.Insert(0, parent);
				parentPath = parent.ParentPath;
			}

			foreach (var ancestor in ancestors)
			{
				ancestor.IsExpanded = true;
			}

			var item = BringIntoView(ancestors.Append(node).ToList());
			if (item == null)
			{
				// 화면에 만들 수 없으면(필터로 숨김 등) 모델에만 표시해 두면, 항목이 만들어질 때 선택된다.
				SetSelectedNode(node);
				node.IsSelected = true;
				return;
			}

			// 컨테이너가 만들어지기 전에 모델의 IsSelected를 먼저 바꾸면 TreeView.SelectedItem이 따라오지 않는다.
			// 그래서 만들어진 컨테이너에서 선택을 다시 일으킨다.
			if (item.IsSelected && !ReferenceEquals(DatabaseTreeView.SelectedItem, node))
			{
				item.IsSelected = false;
			}
			item.IsSelected = true;
			item.Focus();
		}

		private TreeNode? selectedNode;

		/// <summary>
		/// 이전에 선택했던 노드의 선택 표시를 지운다.
		/// 가상화된 트리에서는 컨테이너가 재사용되면서 모델의 IsSelected가 남아, 노드 두 개가 동시에 선택돼 보일 수 있다.
		/// </summary>
		private void SetSelectedNode(TreeNode node)
		{
			if (selectedNode != null && !ReferenceEquals(selectedNode, node))
			{
				selectedNode.IsSelected = false;
			}
			selectedNode = node;
		}

		/// <summary>
		/// 루트부터 경로를 따라 컨테이너를 만들어 가며 마지막 노드의 TreeViewItem을 돌려준다.
		/// </summary>
		private TreeViewItem? BringIntoView(List<TreeNode> pathFromRoot)
		{
			ItemsControl container = DatabaseTreeView;
			TreeViewItem? item = null;

			foreach (var node in pathFromRoot)
			{
				container.ApplyTemplate();
				container.UpdateLayout();

				var index = container.Items.IndexOf(node);
				if (index < 0)
				{
					return null;
				}

				item = container.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
				if (item == null && FindItemsHost(container) is VirtualizingStackPanel panel)
				{
					panel.BringIndexIntoViewPublic(index);
					item = container.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
				}

				if (item == null)
				{
					return null;
				}

				item.BringIntoView();
				container = item;
			}

			return item;
		}

		private static Panel? FindItemsHost(ItemsControl itemsControl)
		{
			var presenter = itemsControl is TreeViewItem treeViewItem
				? treeViewItem.Template?.FindName("ItemsHost", treeViewItem) as ItemsPresenter
				: itemsControl.FindVisualChild<ItemsPresenter>();

			if (presenter == null)
			{
				return null;
			}

			presenter.ApplyTemplate();
			return VisualTreeHelper.GetChildrenCount(presenter) > 0 ? VisualTreeHelper.GetChild(presenter, 0) as Panel : null;
		}
		#endregion

		#region MENU
		#region FILE
		private void Connect_Click(object sender, RoutedEventArgs e)
		{
			var view = new ConnectionView()
			{
				Owner = this
			};
			if (view.ShowDialog() ?? false)
			{
				Refresh();
			}
		}

		private void Exit_Click(object sender, RoutedEventArgs e)
		{
			// Environment.Exit는 정리(설정 저장, WebView2 종료) 없이 바로 끝낸다.
			Close();
		}
		#endregion
		#region VIEW
		private void ViewMenu_Click(object sender, RoutedEventArgs e)
		{
			if (sender is not MenuItem menuItem)
			{
				return;
			}

			ShowOrFocusPane(menuItem.Header.ToString() ?? string.Empty);
		}
		#endregion
		#region TOOL
		private void ExternalExplorer_Click(object sender, RoutedEventArgs e)
		{
			var view = new ExternalExplorerView
			{
				Owner = this
			};
			view.Show();
		}
		#endregion
		#endregion

		#region TREEVIEWITEM EVENT
		private void DatabaseTreeView_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
		{
			var dependencyObject = e.OriginalSource as DependencyObject;
			while (dependencyObject != null && dependencyObject is not TreeViewItem)
			{
				dependencyObject = VisualTreeHelper.GetParent(dependencyObject);
			}

			if (dependencyObject is not TreeViewItem treeViewItem || treeViewItem.DataContext is not TreeNode node)
			{
				return;
			}

			treeViewItem.IsSelected = true;
			treeViewItem.Focus();

			var contextMenu = TreeViewContextMenu.BuildContextMenu(node, TreeViewMenuItem_Click);
			if (contextMenu == null)
			{
				return;
			}

			contextMenu.PlacementTarget = treeViewItem;
			contextMenu.IsOpen = true;
			e.Handled = true;
		}

		public async void TreeViewMenuItem_Click(object sender, RoutedEventArgs e)
		{
			if (sender is not MenuItem { Tag: ContextMenuFunction function, Parent: ContextMenu { Tag: TreeNode node } })
			{
				return;
			}

			await RunNodeFunction(function, node);
		}

		/// <summary>
		/// 컨텍스트 메뉴와 단축키가 함께 쓰는 실행 경로.
		/// </summary>
		public async Task RunNodeFunction(ContextMenuFunction function, TreeNode node)
		{
			var connection = ResourceManager.GetSqlManager(node);
			if (connection == null)
			{
				return;
			}

			try
			{
				await TreeViewContextMenu.ProcessMenu(function, node, connection, DocumentPane);
			}
			catch (Exception ex)
			{
				Common.Log(ex.Message, LogType.Error);
			}
		}

		/// <summary>
		/// 트리에서의 단축키. 자주 쓰는 작업을 마우스 없이 처리하기 위한 것이다.
		/// </summary>
		private async void DatabaseTreeView_PreviewKeyDown(object sender, KeyEventArgs e)
		{
			if (DatabaseTreeView.SelectedItem is not TreeNode node)
			{
				return;
			}

			if (ShouldExpandLazyNodeOnKey(e.Key, Keyboard.Modifiers, node))
			{
				e.Handled = true;
				await TreeViewManager.ExpandAsync(node);
				return;
			}

			var function = TreeViewContextMenu.GetShortcutFunction(e.Key, Keyboard.Modifiers, node);
			if (function == ContextMenuFunction.None)
			{
				return;
			}

			e.Handled = true;

			if (function == ContextMenuFunction.Open)
			{
				await ActivateNodeAsync(node);
				return;
			}

			await RunNodeFunction(function, node);
		}

		#endregion

		/// <summary>
		/// → / + / * 키로 아직 읽지 않은 노드를 펼칠지.
		/// WPF TreeViewItem은 자식이 없으면(HasItems=false) 이 키들을 무시해서, 읽기 전 목록은 키보드로 펼 수 없었다.
		/// </summary>
		public static bool ShouldExpandLazyNodeOnKey(Key key, ModifierKeys modifiers, TreeNode node)
		{
			return key is Key.Right or Key.Add or Key.Multiply
				&& modifiers == ModifierKeys.None
				&& node.IsLazy
				&& !node.IsLoaded
				&& !node.IsExpanded;
		}

		#region STATUS BAR
		/// <summary>
		/// 진행 중인 작업(실행/저장/조회/목록 읽기). 상태 표시줄에 가장 최근 작업과 걸린 시간을 보여 준다.
		/// 실행(F5)에 시간 제한이 없으므로, 오래 걸릴 때 앱이 멈춘 것인지 일하는 중인지 알 수 있게 한다.
		/// </summary>
		private readonly List<Activity> activities = [];
		private readonly DispatcherTimer activityTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
		private string lastCompletedActivity = string.Empty;

		private sealed class Activity(MainWindow owner, string text, bool isCancellable) : IDisposable
		{
			public string Text { get; } = text;
			public bool IsCancellable { get; } = isCancellable;
			public System.Diagnostics.Stopwatch Stopwatch { get; } = System.Diagnostics.Stopwatch.StartNew();
			private bool isDisposed;

			public void Dispose()
			{
				if (isDisposed)
				{
					return;
				}
				isDisposed = true;
				Stopwatch.Stop();

				// await 뒤 다른 스레드에서 끝날 수도 있다. 표시줄은 UI 스레드에서만 고친다.
				if (!owner.Dispatcher.CheckAccess())
				{
					owner.Dispatcher.InvokeAsync(() => owner.EndActivity(this));
					return;
				}

				owner.EndActivity(this);
			}
		}

		/// <summary>
		/// 작업을 시작한다. 돌려준 객체를 Dispose하면 끝난다. UI 스레드에서 불러야 한다.
		/// </summary>
		/// <param name="text">예: "usp_x 실행" → 진행 중에는 "usp_x 실행 중… 3.2초", 끝나면 "usp_x 실행 · 3.4초"</param>
		public IDisposable BeginActivity(string text, bool isCancellable = false)
		{
			var activity = new Activity(this, text, isCancellable);
			activities.Add(activity);
			UpdateStatusBar();
			activityTimer.Start();
			return activity;
		}

		private void EndActivity(Activity activity)
		{
			activities.Remove(activity);
			lastCompletedActivity = $"{activity.Text} · {FormatElapsed(activity.Stopwatch.Elapsed)}";
			if (activities.Count == 0)
			{
				activityTimer.Stop();
			}
			UpdateStatusBar();
		}

		private void UpdateStatusBar()
		{
			if (activities.Count == 0)
			{
				StatusBarText.Text = lastCompletedActivity.Length > 0 ? lastCompletedActivity : "준비";
				StatusBarBorder.Background = (System.Windows.Media.Brush)FindResource("PanelBackground");
				return;
			}

			var current = activities[^1];
			var text = $"{current.Text} 중… {FormatElapsed(current.Stopwatch.Elapsed)}";
			if (activities.Count > 1)
			{
				text += $" (외 {activities.Count - 1}개)";
			}
			if (current.IsCancellable)
			{
				text += " · Alt+Break로 취소";
			}

			StatusBarText.Text = text;
			StatusBarBorder.Background = (System.Windows.Media.Brush)FindResource("RunningBackground");
		}

		public static string FormatElapsed(TimeSpan elapsed)
		{
			return elapsed.TotalSeconds < 60 ? $"{elapsed.TotalSeconds:0.0}초" : $"{(int)elapsed.TotalMinutes}분 {elapsed.Seconds}초";
		}

		/// <summary>
		/// 상태 표시줄 오른쪽에 지금 탭의 연결/DB를 보여 준다(탭의 툴팁과 같은 내용).
		/// </summary>
		private void UpdateStatusBarTarget()
		{
			var document = MainDockingManager.Layout.ActiveContent as LayoutDocument ?? MainDockingManager.Layout.LastFocusedDocument as LayoutDocument;
			StatusBarTarget.Text = document?.ToolTip as string ?? string.Empty;
		}
		#endregion

		#region LAYOUT
		/// <summary>
		/// 탭을 넣을 문서 창. 사용자가 탭을 끌어 창을 나눈 뒤 처음 창을 비우면 AvalonDock이 그 창(EntryDocumentPane)을 레이아웃에서 떼어 낸다.
		/// 예전에는 떼어 낸 창에 탭을 계속 넣어서, 그 뒤로 여는 탭이 화면에 나타나지 않았다.
		/// </summary>
		public LayoutDocumentPane DocumentPane
		{
			get
			{
				if (EntryDocumentPane.Root != null)
				{
					return EntryDocumentPane;
				}

				var panes = MainDockingManager.Layout.Descendents().OfType<LayoutDocumentPane>().Where(x => x.Root != null).ToList();
				var docked = panes.Where(x => !IsFloating(x)).ToList();
				return docked.FirstOrDefault(x => x.SelectedContent?.IsActive == true)
					?? docked.FirstOrDefault()
					?? panes.FirstOrDefault()
					?? EntryDocumentPane;
			}
		}

		/// <summary>
		/// 쿼리 결과/메시지 탭을 넣을 창. 로그 패널을 다른 곳으로 옮겨 아래 창(StatusPanel)이 비면 AvalonDock이 그 창을 떼어 낸다.
		/// 예전에는 떼어 낸 창에 결과를 계속 넣어서 실행 결과가 보이지 않았다.
		/// 로그/결과 패널이 붙어 있는 창을 쓰고, 그런 창이 없으면(로그 패널을 띄웠거나 숨김) 아래 창을 원래 자리에 다시 붙인다.
		/// </summary>
		public LayoutAnchorablePane ResultPane
		{
			get
			{
				if (FindResultPane() is LayoutAnchorablePane pane)
				{
					return pane;
				}

				// 문서 창이 들어 있는 세로 패널의 아래에 붙인다. 없으면 맨 바깥 패널에 붙인다.
				var documentPanel = AvalonDock.Layout.Extensions.FindParent<LayoutPanel>(DocumentPane);
				var target = documentPanel is { Orientation: Orientation.Vertical } && documentPanel.Root != null ? documentPanel : MainDockingManager.Layout.RootPanel;
				target.Children.Add(StatusPanel);
				return StatusPanel;
			}
		}

		/// <summary>
		/// 결과/로그 탭이 붙어 있는(주 창 안의) 창. 레이아웃을 바꾸지 않고 찾기만 한다. 없으면 null.
		/// </summary>
		public LayoutAnchorablePane? FindResultPane()
		{
			if (StatusPanel.Root != null)
			{
				return StatusPanel;
			}

			return MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>()
				.Where(x => x.ContentId == ResultPanelManager.LogContentId || ResultPanelManager.IsResultContentId(x.ContentId))
				.Select(x => x.Parent)
				.OfType<LayoutAnchorablePane>()
				.FirstOrDefault(x => x.Root != null && !IsFloating(x));
		}

		private static bool IsFloating(ILayoutElement element) => AvalonDock.Layout.Extensions.FindParent<LayoutFloatingWindow>(element) != null;
		#endregion

		/// <summary>
		/// 숨긴 패널을 다시 보여주거나 활성화한다.
		/// 예전에는 숨기지 않은 패널을 메뉴로 열면 같은 제목의 빈 패널을 새로 만들었다.
		/// </summary>
		public void ShowOrFocusPane(string title)
		{
			var anchorable = MainDockingManager.Layout.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(x => x.Title == title)
				?? MainDockingManager.Layout.Hidden.FirstOrDefault(x => x.Title == title);

			if (anchorable == null)
			{
				return;
			}

			if (anchorable.IsHidden)
			{
				anchorable.Show();
			}

			anchorable.IsSelected = true;
			anchorable.IsActive = true;
		}

		#region LOGS MENU
		private void CopyLog_Click(object sender, RoutedEventArgs e)
		{
			Common.SetClipboardText(GetLogText());
		}

		private void CopyLatestLog_Click(object sender, RoutedEventArgs e)
		{
			// 로그가 비어 있으면 Last()가 예외를 던졌다.
			var latest = GetLogText().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
			if (!string.IsNullOrEmpty(latest))
			{
				Common.SetClipboardText(latest);
			}
		}

		private string GetLogText()
		{
			return new TextRange(StatusTextBlock.Document.ContentStart, StatusTextBlock.Document.ContentEnd).Text;
		}
		#endregion

		private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
		{
			if (!ShouldOpenQuickOpen(e.Key, Keyboard.Modifiers, Keyboard.FocusedElement))
			{
				return;
			}

			e.Handled = true;
			OpenQuickOpen();
		}

		/// <summary>
		/// ` 키로 Quick Open을 띄울지. 필터 입력란 등에서 `를 입력할 때는 띄우지 않는다
		/// (예전에는 입력란에 `가 들어가면서 Quick Open 창까지 떴다).
		/// </summary>
		public static bool ShouldOpenQuickOpen(Key key, ModifierKeys modifiers, IInputElement? focusedElement)
		{
			return key == Key.OemTilde && modifiers == ModifierKeys.None && focusedElement is not TextBoxBase;
		}

		private void OpenQuickOpen()
		{
			var quickOpenView = new QuickOpenView
			{
				CurrentDatabaseNode = CurrentDatabaseNode,
				Owner = this
			};

			if (!(quickOpenView.ShowDialog() ?? false) || quickOpenView.SelectedNode is not TreeNode selectedNode)
			{
				return;
			}

			_ = DocumentPane.OpenTabAsync(selectedNode);
		}
	}
}
