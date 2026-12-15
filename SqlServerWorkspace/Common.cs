using SqlServerWorkspace.Enums;

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace SqlServerWorkspace
{
	public class Common
	{
		/// <summary>
		/// 로그 패널에 남겨 둘 최대 줄 수. 넘치면 오래된 줄부터 지운다.
		/// 예전에는 계속 쌓여 오래 켜 두면 로그 패널(RichTextBox)이 눈에 띄게 느려졌다.
		/// </summary>
		public const int MaxLogParagraphs = 2000;

		public static Window MainWindow => Application.Current?.MainWindow!;

		public static void Log(string text, LogType type = LogType.Info)
		{
			var application = Application.Current;
			if (application == null)
			{
				return;
			}

			if (!application.Dispatcher.CheckAccess())
			{
				// 백그라운드 스레드에서 불려도 UI 스레드에서 쓴다.
				application.Dispatcher.InvokeAsync(() => Log(text, type));
				return;
			}

			if (application.MainWindow is not MainWindow mainWindow)
			{
				return;
			}

			var currentTab = mainWindow.DocumentPane.GetCurrentTab();
			var tabHeader = currentTab == null ? string.Empty : currentTab.Title;

			var paragraph = new Paragraph()
			{
				Margin = new Thickness(0, 0, 0, 2),
				LineHeight = double.NaN
			};

			// 시각과 탭 이름은 흐리게, 내용은 종류별 색으로 쓴다(날짜는 빼고 시각만).
			var prefix = string.IsNullOrEmpty(tabHeader) ? $"{DateTime.Now:HH:mm:ss.fff}  " : $"{DateTime.Now:HH:mm:ss.fff}  {tabHeader}  ";
			paragraph.Inlines.Add(new Run(prefix) { Foreground = (SolidColorBrush)application.FindResource("MutedForeground") });
			paragraph.Inlines.Add(new Run(text)
			{
				Foreground = type switch
				{
					LogType.Info => (SolidColorBrush)application.FindResource("InfoColor"),
					LogType.Success => (SolidColorBrush)application.FindResource("SuccessColor"),
					LogType.Warning => (SolidColorBrush)application.FindResource("WarningColor"),
					LogType.Error => (SolidColorBrush)application.FindResource("ErrorColor"),
					_ => (SolidColorBrush)application.FindResource("InfoColor")
				}
			});

			var blocks = mainWindow.StatusTextBlock.Document.Blocks;
			blocks.Add(paragraph);
			while (blocks.Count > MaxLogParagraphs)
			{
				blocks.Remove(blocks.FirstBlock);
			}

			mainWindow.StatusTextBlock.ScrollToEnd();

			SetStatusPanelSelectedIndex(ResultPanelManager.LogContentId);
		}

		/// <summary>
		/// 상태 표시줄에 진행 중인 작업을 띄운다. 돌려준 객체를 Dispose하면 끝난다(걸린 시간이 남는다).
		/// 다른 스레드에서 부르면 창을 만질 수 없으므로 표시하지 않는다(예외를 던지지 않는다).
		/// </summary>
		public static IDisposable BeginActivity(string text, bool isCancellable = false)
		{
			var application = Application.Current;
			if (application == null || !application.Dispatcher.CheckAccess())
			{
				return NoActivity.Instance;
			}

			return application.MainWindow is MainWindow mainWindow ? mainWindow.BeginActivity(text, isCancellable) : NoActivity.Instance;
		}

		private sealed class NoActivity : IDisposable
		{
			public static readonly NoActivity Instance = new();

			public void Dispose()
			{
			}
		}

		public static void RefreshMainWindow()
		{
			var application = Application.Current;
			if (application == null)
			{
				return;
			}

			// Application.MainWindow는 UI 스레드에서만 읽을 수 있다.
			if (!application.Dispatcher.CheckAccess())
			{
				application.Dispatcher.InvokeAsync(RefreshMainWindow);
				return;
			}

			if (application.MainWindow is MainWindow mainWindow)
			{
				mainWindow.Refresh();
			}
		}

		public static void SetStatusPanelSelectedIndex(string contentId)
		{
			if (MainWindow is MainWindow mainWindow)
			{
				// 없는 탭이면 -1이 들어가 하단 패널이 아무것도 선택하지 않은 상태가 됐다.
				// 로그를 남길 때마다 창을 다시 붙이지 않도록 찾기만 한다.
				// 로그 패널을 Object Explorer 옆으로 옮겼으면 로그가 남을 때마다 트리가 가려지므로, 로그/결과 탭만 있는 창에서만 고른다.
				if (mainWindow.FindResultPane() is { } pane && pane.Children.All(x => x.ContentId == ResultPanelManager.LogContentId || ResultPanelManager.IsResultContentId(x.ContentId)))
				{
					ResultPanelManager.Select(pane, contentId);
				}
			}
		}

		/// <summary>
		/// 클립보드는 다른 프로그램(클립보드 관리자 등)이 잠깐 잡고 있으면 COMException을 던진다. 몇 번 다시 시도한다.
		/// </summary>
		public static bool SetClipboardText(string text)
		{
			for (int i = 0; i < 5; i++)
			{
				try
				{
					Clipboard.SetText(text ?? string.Empty);
					return true;
				}
				catch (COMException) when (i < 4)
				{
					Thread.Sleep(50);
				}
				catch (Exception ex)
				{
					Log($"클립보드에 복사하지 못했습니다: {ex.Message}", LogType.Error);
					return false;
				}
			}

			return false;
		}
	}
}
