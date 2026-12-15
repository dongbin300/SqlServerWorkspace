using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 창 제목 표시줄을 어둡게 그린다(Windows 10 20H1 이상, Windows 11). 지원하지 않는 Windows에서는 아무것도 하지 않는다.
	/// 예전에는 본문은 어두운데 제목 표시줄만 흰색이라 창이 위아래로 갈라져 보였다.
	/// </summary>
	public static class WindowTheme
	{
		private const int DwmUseImmersiveDarkMode = 20;
		private const int DwmUseImmersiveDarkModeBefore20H1 = 19;

		[DllImport("dwmapi.dll")]
		private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

		private static readonly ConditionalWeakTable<Window, object> applied = [];
		private static bool isRegistered;

		/// <summary>
		/// 앱의 모든 창(대화상자, 떠 있는 패널 포함)에 적용한다. 앱 시작 때 한 번 부른다.
		/// </summary>
		public static void Register()
		{
			if (isRegistered)
			{
				return;
			}
			isRegistered = true;

			// 창 핸들은 생겼지만 아직 화면에 보이기 전(처음 크기가 정해질 때)에 바꿔야 처음부터 어둡게 그려진다.
			// 보인 뒤(Loaded)에 바꾸면 Windows 10은 제목 표시줄 바탕을 다시 그리지 않아, 흰 바탕에 흰 글자/버튼이 남았다.
			EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.SizeChangedEvent, new SizeChangedEventHandler(OnWindowEvent));
			EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnWindowEvent));
		}

		private static void OnWindowEvent(object sender, RoutedEventArgs e)
		{
			if (sender is Window window && !applied.TryGetValue(window, out _) && UseDarkTitleBar(window))
			{
				applied.Add(window, true);
			}
		}

		/// <returns>적용했으면 true(창 핸들이 아직 없거나 지원하지 않는 Windows면 false)</returns>
		public static bool UseDarkTitleBar(Window window)
		{
			var handle = new WindowInteropHelper(window).Handle;
			if (handle == IntPtr.Zero)
			{
				return false;
			}

			var enabled = 1;
			return DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref enabled, sizeof(int)) == 0
				|| DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int)) == 0;
		}
	}
}
