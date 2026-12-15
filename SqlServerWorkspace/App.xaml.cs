using SqlServerWorkspace.Enums;

using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SqlServerWorkspace
{
	/// <summary>
	/// Interaction logic for App.xaml
	/// </summary>
	public partial class App : Application
	{
		private static readonly Lock CrashLogLock = new();

		protected override void OnStartup(StartupEventArgs e)
		{
			// 예외 하나 때문에 프로세스가 통째로 종료되지 않도록 전역 처리기를 건다.
			DispatcherUnhandledException += OnDispatcherUnhandledException;
			AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
			TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

			TabManager.PrepareEnvironment();

			// 제목 표시줄도 어둡게(본문과 같은 색 계열로)
			WindowTheme.Register();

			base.OnStartup(e);
		}

		private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
		{
			WriteCrashLog("UI", e.Exception);

			// 메인 창이 뜨기 전 예외까지 삼키면 창 없는 좀비 프로세스가 된다. 이때는 그대로 종료시킨다.
			if (MainWindow == null)
			{
				MessageBox.Show(
					$"시작 중 오류가 발생했습니다.{Environment.NewLine}{Environment.NewLine}{e.Exception.Message}{Environment.NewLine}{Environment.NewLine}자세한 내용: {AppPaths.CrashLogFile}",
					"SQL Server Workspace",
					MessageBoxButton.OK,
					MessageBoxImage.Error);
				return;
			}

			ReportToStatusPanel(e.Exception);

			// UI 스레드 예외는 앱을 살려둔다. 원인은 로그 패널과 crash.log에 남는다.
			e.Handled = true;
		}

		private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
		{
			// 여기까지 오면 프로세스 종료를 막을 수 없다. 기록만 남긴다.
			WriteCrashLog("AppDomain", e.ExceptionObject as Exception);
		}

		private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
		{
			WriteCrashLog("Task", e.Exception);
			e.SetObserved();
		}

		private static void ReportToStatusPanel(Exception exception)
		{
			try
			{
				Common.Log($"처리되지 않은 오류: {exception.Message}", LogType.Error);
			}
			catch
			{
				// 로그 패널이 아직 준비되지 않았거나 이미 닫힌 상태일 수 있다.
			}
		}

		private static void WriteCrashLog(string source, Exception? exception)
		{
			if (exception == null)
			{
				return;
			}

			try
			{
				var text = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}][PID {Environment.ProcessId}][{source}]{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}";

				lock (CrashLogLock)
				{
					File.AppendAllText(AppPaths.CrashLogFile, text);
				}
			}
			catch
			{
				// 로그 기록 실패로 다시 예외를 던지면 안 된다.
			}
		}
	}
}
