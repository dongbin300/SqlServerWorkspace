using SqlServerWorkspace.Views;

using System.Windows;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 이름 입력/확인 대화상자. 테스트에서는 대화상자 대신 정해진 답을 돌려주도록 바꿔 끼운다.
	/// </summary>
	public static class UserPrompt
	{
		/// <summary>
		/// (제목, 처음 값) → 입력한 이름. 취소하면 null.
		/// </summary>
		public static Func<string, string, string?> AskName { get; set; } = DefaultAskName;

		/// <summary>
		/// (메시지, 제목) → 예/아니오.
		/// </summary>
		public static Func<string, string, bool> Confirm { get; set; } = DefaultConfirm;

		/// <summary>
		/// 알림(확인 버튼 하나).
		/// </summary>
		public static Action<string> Alert { get; set; } = DefaultAlert;

		public static void Reset()
		{
			AskName = DefaultAskName;
			Confirm = DefaultConfirm;
			Alert = DefaultAlert;
		}

		private static void DefaultAlert(string message)
		{
			var owner = GetOwner();
			if (owner != null)
			{
				MessageBox.Show(owner, message);
			}
			else
			{
				MessageBox.Show(message);
			}
		}

		private static string? DefaultAskName(string title, string initialName)
		{
			var view = new NameView
			{
				Owner = GetOwner(),
				Title = title,
				NameText = initialName
			};

			return (view.ShowDialog() ?? false) ? view.NameText : null;
		}

		private static bool DefaultConfirm(string message, string title)
		{
			var owner = GetOwner();
			var result = owner != null
				? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning)
				: MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning);

			return result == MessageBoxResult.Yes;
		}

		/// <summary>
		/// 지금 활성 창(연결 편집, 테이블 편집 같은 대화상자 포함). 주 창을 소유자로 두면 대화상자 뒤에 가려질 수 있다.
		/// </summary>
		private static Window? GetOwner()
		{
			return Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive) ?? Common.MainWindow;
		}
	}
}
