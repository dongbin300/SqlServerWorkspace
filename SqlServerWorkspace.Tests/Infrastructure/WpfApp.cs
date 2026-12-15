using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;

namespace SqlServerWorkspace.Tests.Infrastructure
{
	/// <summary>
	/// WPF 컨트롤은 STA 스레드에서, 그리고 Application 리소스(App.xaml)가 있어야 만들 수 있다.
	/// Application은 프로세스당 하나만 만들 수 있으므로 테스트 전체가 하나의 UI 스레드를 공유한다.
	/// </summary>
	public static class WpfApp
	{
		private static readonly Lazy<Dispatcher> LazyDispatcher = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

		public static Dispatcher Dispatcher => LazyDispatcher.Value;

		private static Dispatcher Start()
		{
			Dispatcher? dispatcher = null;
			Exception? error = null;
			using var ready = new ManualResetEventSlim();

			var thread = new Thread(() =>
			{
				try
				{
					// pack URI(아이콘 등)가 테스트 호스트가 아닌 앱 어셈블리를 기준으로 풀리게 한다.
					// Application.ResourceAssembly는 진입 어셈블리가 있으면 바꿀 수 없으므로 진입 어셈블리 자체를 바꾼다.
					System.Reflection.Assembly.SetEntryAssembly(typeof(App).Assembly);

					var app = new App();
					app.InitializeComponent();

					// App.xaml은 메인 창을 닫으면 종료(OnMainWindowClose)한다. 테스트는 창을 여러 번 열고 닫으므로 직접 종료할 때까지 유지한다.
					// InitializeComponent가 XAML 값을 덮어쓰므로 반드시 그 뒤에 지정한다.
					app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

					dispatcher = Dispatcher.CurrentDispatcher;
				}
				catch (Exception ex)
				{
					error = ex;
				}
				finally
				{
					ready.Set();
				}

				if (error == null)
				{
					Dispatcher.Run();
				}
			})
			{
				IsBackground = true,
				Name = "WPF test UI thread"
			};
			thread.SetApartmentState(ApartmentState.STA);
			thread.Start();
			ready.Wait();

			if (error != null)
			{
				ExceptionDispatchInfo.Capture(error).Throw();
			}

			return dispatcher!;
		}

		public static void Run(Action action)
		{
			Dispatcher.Invoke(action);
		}

		public static T Run<T>(Func<T> func)
		{
			return Dispatcher.Invoke(func);
		}

		/// <summary>
		/// UI 스레드에서 비동기 작업을 끝까지 실행한다. await 이후의 연속 작업도 UI 스레드에서 돈다.
		/// </summary>
		public static Task RunAsync(Func<Task> func)
		{
			return Dispatcher.InvokeAsync(func).Task.Unwrap();
		}

		public static Task<T> RunAsync<T>(Func<Task<T>> func)
		{
			return Dispatcher.InvokeAsync(func).Task.Unwrap();
		}

		/// <summary>
		/// 대기 중인 디스패처 작업(바인딩, 레이아웃, BeginInvoke 등)을 모두 처리한다. UI 스레드에서 호출해야 한다.
		/// </summary>
		public static void DoEvents()
		{
			var frame = new DispatcherFrame();
			Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
			Dispatcher.PushFrame(frame);
		}

		/// <summary>
		/// 조건이 참이 될 때까지 메시지를 처리하며 기다린다. UI 스레드에서 호출해야 한다.
		/// </summary>
		public static bool WaitUntil(Func<bool> condition, int timeoutMilliseconds = 10000)
		{
			var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
			while (DateTime.UtcNow < deadline)
			{
				DoEvents();
				if (condition())
				{
					return true;
				}
				Thread.Sleep(10);
			}

			DoEvents();
			return condition();
		}
	}
}
