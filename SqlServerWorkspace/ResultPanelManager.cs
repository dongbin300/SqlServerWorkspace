using AvalonDock.Layout;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.Extensions;
using SqlServerWorkspace.Views.CustomControls;

using System.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 하단 패널(StatusPanel)의 쿼리 결과 탭. ContentId로 구분한다: 로그 "LOG", 결과셋 "RESULT_0".., 메시지 "MSG".
	/// </summary>
	public static class ResultPanelManager
	{
		public const string LogContentId = "LOG";
		public const string MessageContentId = "MSG";
		public const string ResultContentIdPrefix = "RESULT_";

		public static bool IsResultContentId(string? contentId)
		{
			return contentId != null && (contentId.StartsWith(ResultContentIdPrefix, StringComparison.Ordinal) || contentId == MessageContentId);
		}

		/// <summary>
		/// 이전 결과 탭을 지우고 새 결과를 보여준다.
		/// 예전에는 결과셋 수가 줄어도 이전 실행의 Result 2, 3 탭이 옛 데이터를 담은 채 남아 헷갈렸다.
		/// </summary>
		public static void ShowResults(LayoutAnchorablePane statusPanel, MultipleQueryResult result)
		{
			ClearResults(statusPanel);

			for (int i = 0; i < result.Tables.Count; i++)
			{
				AddPane(statusPanel, $"{ResultContentIdPrefix}{i}", $"Result {i + 1}", CreateDataGridWithRowCount(result.Tables[i]));
			}

			if (result.HasMessages)
			{
				var messageTable = new DataTable();
				messageTable.Columns.Add("Message");
				foreach (var message in result.Messages)
				{
					messageTable.Rows.Add(message);
				}

				AddPane(statusPanel, MessageContentId, "Messages", CreateDataGridWithRowCount(messageTable));
			}

			if (result.HasTables)
			{
				Select(statusPanel, $"{ResultContentIdPrefix}{result.Tables.Count - 1}");
			}
			else if (result.HasMessages)
			{
				Select(statusPanel, MessageContentId);
			}
		}

		/// <summary>
		/// 결과/메시지 탭을 모두 없앤다. 사용자가 닫아(숨겨) 둔 것, 다른 창으로 옮기거나 띄워 둔 것,
		/// 자동 숨김(가장자리 탭)으로 둔 것도 같이 정리한다. 남겨 두면 옛 데이터를 담은 같은 ContentId의 탭이 쌓였다.
		/// </summary>
		public static void ClearResults(LayoutAnchorablePane statusPanel)
		{
			var hidden = statusPanel.Root?.Hidden;
			if (hidden != null)
			{
				foreach (var anchorable in hidden.Where(x => IsResultContentId(x.ContentId)).ToList())
				{
					hidden.Remove(anchorable);
				}
			}

			var anchorables = statusPanel.Root is LayoutRoot root
				? root.Descendents().OfType<LayoutAnchorable>()
				: statusPanel.Children.OfType<LayoutAnchorable>();

			foreach (var anchorable in anchorables.Where(x => IsResultContentId(x.ContentId)).ToList())
			{
				// 창(LayoutAnchorablePane)이나 자동 숨김 묶음(LayoutAnchorGroup) 안에 있다.
				if (anchorable.Parent is ILayoutContainer container and not LayoutRoot)
				{
					container.RemoveChild(anchorable);
				}
			}
		}

		public static void Select(LayoutAnchorablePane statusPanel, string contentId)
		{
			var index = statusPanel.Children.OfType<LayoutAnchorable>().ToList().FindIndex(x => x.ContentId == contentId);
			if (index >= 0)
			{
				statusPanel.SelectedContentIndex = index;
			}
		}

		private static void AddPane(LayoutAnchorablePane statusPanel, string contentId, string title, object content)
		{
			statusPanel.Children.Add(new LayoutAnchorable
			{
				ContentId = contentId,
				Title = title,
				Content = content
			});
		}

		/// <summary>
		/// 데이터그리드와 행 수 표시를 포함하는 컨테이너를 생성
		/// </summary>
		public static Grid CreateDataGridWithRowCount(DataTable table)
		{
			var grid = new Grid();
			grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
			grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

			var dataGrid = new AdvanceDataGrid()
			{
				Style = (Style)Application.Current.Resources["DarkDataGridSimple"],
				ItemsSource = table.DefaultView
			};
			dataGrid.FillSqlDataTableSimple(table);
			grid.Children.Add(dataGrid);

			var rowCountBorder = new Border
			{
				Background = Application.Current.Resources["DarkBackground"] as Brush,
				BorderBrush = Application.Current.Resources["DarkForeground"] as Brush,
				BorderThickness = new Thickness(0, 1, 0, 0),
				Padding = new Thickness(8, 4, 8, 4)
			};
			Grid.SetRow(rowCountBorder, 1);

			rowCountBorder.Child = new TextBlock
			{
				Text = $"총 {table.Rows.Count:N0}건",
				Foreground = Application.Current.Resources["DarkForeground"] as Brush,
				FontSize = 12,
				HorizontalAlignment = HorizontalAlignment.Right
			};

			grid.Children.Add(rowCountBorder);
			return grid;
		}
	}
}
