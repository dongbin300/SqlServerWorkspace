using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SqlServerWorkspace.Tests.Infrastructure
{
	/// <summary>
	/// 테스트용 MainWindow 생성/정리와 시각 트리 도우미. 모두 UI 스레드에서 불러야 한다.
	/// </summary>
	internal static class TestWindows
	{
		public static MainWindow CreateMainWindow()
		{
			UserPrompt.Reset();

			var window = new MainWindow
			{
				Left = -20000,
				Top = -20000,
				Width = 1200,
				Height = 800,
				ShowActivated = false,
				ShowInTaskbar = false
			};

			// Common.Log/Refresh가 이 창을 쓰게 한다.
			Application.Current.MainWindow = window;
			window.Show();
			WpfApp.DoEvents();
			return window;
		}

		public static void Close(MainWindow window)
		{
			UserPrompt.Reset();

			// 정적 RootNodes와의 바인딩을 끊어 다른 테스트(다른 스레드)에서 컬렉션을 바꿔도 이 창이 반응하지 않게 한다.
			window.DatabaseTreeView.ItemsSource = null;
			window.Close();
			ResourceManager.RootNodes.Clear();
			ResourceManager.Connections.Clear();
		}

		public static TreeNode AddServer(string connectionId, params (string Database, string Title, int Count)[] databases)
		{
			var server = new TreeNode(connectionId, TreeNodeType.ServerNode, TreePath.Root(connectionId), ResourceManager.ServerIcon, ResourceManager.ServerIconColor, true) { IsLoaded = true };
			foreach (var (database, title, count) in databases)
			{
				var databaseNode = TreeViewManager.CreateDatabaseNode(connectionId, database);
				databaseNode.IsExpanded = true;
				var titleNode = databaseNode.Children.Single(x => x.Name == title);
				var childType = TreeViewManager.GetChildType(titleNode.Type);
				titleNode.Children = new System.Collections.ObjectModel.ObservableCollection<TreeNode>(
					Enumerable.Range(0, count).Select(i => TreeViewManager.CreateObjectNode(titleNode.Path, $"obj_{i:0000}", childType)));
				titleNode.IsLoaded = true;
				titleNode.IsExpanded = true;
				server.Children.Add(databaseNode);
			}

			ResourceManager.RootNodes.Add(server);
			return server;
		}

		public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
		{
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
			{
				var child = VisualTreeHelper.GetChild(root, i);
				if (child is T match)
				{
					yield return match;
				}

				foreach (var descendant in Descendants<T>(child))
				{
					yield return descendant;
				}
			}
		}

		public static TreeViewItem? FindItem(ItemsControl root, TreeNode node)
		{
			return Descendants<TreeViewItem>(root).FirstOrDefault(x => ReferenceEquals(x.DataContext, node));
		}

		/// <summary>
		/// 트리 항목 머리글(Bd)을 마우스로 누른 것처럼 이벤트를 올린다. clickCount 2는 더블클릭의 두 번째 누름이다.
		/// </summary>
		public static void Click(TreeViewItem item, int clickCount = 1)
		{
			var border = (Border)item.Template.FindName("Bd", item);
			var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
			{
				RoutedEvent = UIElement.MouseLeftButtonDownEvent,
				Source = border
			};
			typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!.SetValue(args, clickCount);
			border.RaiseEvent(args);
		}
	}
}
