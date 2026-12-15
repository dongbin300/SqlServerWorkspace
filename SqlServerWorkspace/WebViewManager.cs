using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

using SqlServerWorkspace.Data;

using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SqlServerWorkspace
{
	/// <summary>
	/// WebView2 ↔ Monaco(monaco.html) 브릿지. JS 함수 시그니처를 바꾸면 monaco.html도 같이 고쳐야 한다.
	/// </summary>
	public static class WebViewManager
	{
		/// <summary>
		/// 이 시간 안에 에디터가 준비되지 않으면 실패로 본다.
		/// </summary>
		public static TimeSpan EditorReadyTimeout { get; set; } = TimeSpan.FromSeconds(30);

		/// <summary>
		/// Resources 폴더를 여는 가상 호스트 이름(실제 인터넷 주소가 아니다. .example은 쓰이지 않도록 예약된 도메인).
		/// </summary>
		public const string EditorHostName = "editor.ssw.example";

		/// <summary>
		/// 문자열을 JS 문자열 리터럴로 바꾼다. JSON 문자열은 그대로 올바른 JS 리터럴이다.
		/// 예전에는 작은따옴표/큰따옴표/줄바꿈만 손으로 바꾸고 역슬래시는 그대로 넣어,
		/// 'C:\temp\new' 같은 본문이 탭/줄바꿈으로 바뀐 채 에디터에 들어갔고 Ctrl+S로 그대로 저장됐다.
		/// </summary>
		public static string ToJavaScriptString(string text)
		{
			return JsonSerializer.Serialize(text ?? string.Empty, JavaScriptStringOptions);
		}

		/// <summary>
		/// 기본 인코더(ASCII 밖의 문자를 모두 \uXXXX로)를 그대로 쓴다.
		/// 완화된 인코더는 U+2028/U+2029(줄 구분자)를 그대로 내보내는데, 이 문자가 든 스크립트를 ExecuteScriptAsync로 보내면
		/// 응답이 영영 오지 않고 그 뒤의 모든 호출(저장/실행/텍스트 읽기)까지 멈췄다. 웹 페이지에서 복사한 SQL에 흔히 섞여 들어온다.
		/// </summary>
		private static readonly JsonSerializerOptions JavaScriptStringOptions = new()
		{
			Encoder = JavaScriptEncoder.Default
		};

		/// <summary>
		/// WebView2를 초기화하고 monaco.html을 띄운 뒤 에디터가 준비될 때까지 기다린다.
		/// </summary>
		/// <returns>성공하면 null, 실패하면 원인. 로그는 호출부가 남긴다(초기화 중에 탭을 닫은 경우는 남기지 않기 위해).</returns>
		public static async Task<string?> InitializeEditorAsync(this WebView2 webView, string userDataFolder)
		{
			try
			{
				var environment = await GetEnvironmentAsync(userDataFolder);
				await webView.EnsureCoreWebView2Async(environment);

				var settings = webView.CoreWebView2.Settings;
				settings.IsScriptEnabled = true;
				// 브라우저 단축키(Ctrl+R/F5 새로고침, Ctrl+P 인쇄, Ctrl+S 페이지 저장 등)를 끈다.
				// 새로고침되면 NavigationCompleted가 다시 돌면서 DB 내용으로 에디터를 덮어써 편집 중인 내용이 사라졌다.
				// 꺼도 KeyDown(F5/F6/Ctrl+S)은 그대로 올라온다.
				settings.AreBrowserAcceleratorKeysEnabled = false;
				settings.AreDefaultContextMenusEnabled = true;
				// 앱에 포함된 파일만 띄우므로 SmartScreen 평판 확인(인터넷 왕복)을 끈다.
				// 켜 두면 가상 호스트(https) 주소로 이동할 때마다 확인을 기다려, 망 상태에 따라 탭 하나 여는 데 2초 넘게 걸렸다.
				settings.IsReputationCheckingRequired = false;

				var navigation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
				void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e) => navigation.TrySetResult(e.IsSuccess);

				// Resources 폴더(monaco.html + Monaco 파일)를 가상 호스트로 연다.
				// 예전에는 페이지를 문자열로 띄우고 Monaco를 CDN에서 받아, 탭을 열 때마다 인터넷을 기다렸고(느리거나 막힌 사내망에서는 뜨지 않음)
				// 출처가 달라 Monaco 작업자(web worker)도 쓰지 못했다.
				webView.CoreWebView2.SetVirtualHostNameToFolderMapping(EditorHostName, AppPaths.ResourcesDirectory, CoreWebView2HostResourceAccessKind.Allow);

				// 이벤트를 먼저 걸고 이동해야 완료 신호를 놓치지 않는다.
				webView.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
				try
				{
					webView.CoreWebView2.Navigate($"https://{EditorHostName}/monaco.html");

					if (!await navigation.Task)
					{
						return "에디터 페이지를 열지 못했습니다.";
					}
				}
				finally
				{
					if (webView.CoreWebView2 != null)
					{
						webView.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
					}
				}

				if (!await webView.WaitForEditorReadyAsync(EditorReadyTimeout))
				{
					return $"에디터(Monaco)를 불러오지 못했습니다. 프로그램 폴더에 Resources/monaco 파일이 있는지 확인하세요({AppPaths.ResourcesDirectory}).";
				}

				return null;
			}
			catch (Exception ex)
			{
				// 조용히 무시하면 빈 탭만 남아 원인을 알 수 없다.
				return $"에디터 초기화 실패: {ex.Message}";
			}
		}

		private static readonly Dictionary<string, Task<CoreWebView2Environment>> environments = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>
		/// 탭마다 환경을 새로 만들지 않고 하나를 재사용한다.
		/// </summary>
		private static Task<CoreWebView2Environment> GetEnvironmentAsync(string userDataFolder)
		{
			if (!environments.TryGetValue(userDataFolder, out var task) || task.IsFaulted || task.IsCanceled)
			{
				task = CoreWebView2Environment.CreateAsync(null, userDataFolder);
				environments[userDataFolder] = task;
			}

			return task;
		}

		/// <summary>
		/// monaco.html은 Monaco를 비동기로 받아 온 뒤 window.editorReady를 true로 바꾼다.
		/// 페이지 이동 완료만 보고 setEditorText를 부르면 함수가 아직 없어 빈 에디터가 남을 수 있었다.
		/// </summary>
		public static async Task<bool> WaitForEditorReadyAsync(this WebView2 webView, TimeSpan timeout)
		{
			var deadline = DateTime.UtcNow + timeout;
			while (DateTime.UtcNow < deadline)
			{
				if (webView.CoreWebView2 == null)
				{
					return false;
				}

				string result;
				try
				{
					result = await webView.CoreWebView2.ExecuteScriptAsync("window.editorReady === true").WaitAsync(deadline - DateTime.UtcNow);
				}
				catch (TimeoutException)
				{
					return false;
				}

				if (result == "true")
				{
					return true;
				}

				await Task.Delay(50);
			}

			return false;
		}

		/// <summary>
		/// 스크립트 실행 응답을 기다리는 최대 시간. 렌더러가 멈추면 저장/실행이 소리 없이 영원히 기다리지 않게 오류로 알린다.
		/// </summary>
		public static TimeSpan ScriptTimeout { get; set; } = TimeSpan.FromSeconds(30);

		private static async Task<string> ExecuteEditorScriptAsync(WebView2 webView, string script)
		{
			try
			{
				return await webView.CoreWebView2.ExecuteScriptAsync(script).WaitAsync(ScriptTimeout);
			}
			catch (TimeoutException)
			{
				throw new TimeoutException("에디터가 응답하지 않습니다. 탭을 닫고 다시 열어 주세요.");
			}
		}

		public static async Task<string> GetEditorText(this WebView2 webView)
		{
			string editorText = await ExecuteEditorScriptAsync(webView, "getEditorText();");
			return JsonSerializer.Deserialize<string>(editorText) ?? string.Empty;
		}

		public static async Task SetEditorText(this WebView2 webView, string text)
		{
			await ExecuteEditorScriptAsync(webView, $"setEditorText({ToJavaScriptString(SqlScript.NormalizeNewLines(text))});");
		}

		public static async Task<string> GetSelectedText(this WebView2 webView)
		{
			string selectedText = await ExecuteEditorScriptAsync(webView, "getSelectedText();");
			return JsonSerializer.Deserialize<string>(selectedText) ?? string.Empty;
		}

		/// <summary>
		/// 자동완성용 개체 이름을 종류별 이름 배열로 넘긴다({ t, v, f, p }). 제안 객체는 에디터 쪽에서 입력한 낱말로 걸러 만든다.
		/// 예전에는 이름마다 제안 객체를 만들어 넘겨, 개체가 수만 개인 DB에서는 탭을 열 때마다 수 MB를 보내고
		/// 입력할 때마다 전체 목록으로 제안을 계산해 에디터가 버벅였다.
		/// JSON을 문자열로 감싸지 않고 JS 객체 리터럴로 그대로 넘긴다(작은따옴표로 감싸면 이름의 역슬래시/따옴표에서 깨졌다).
		/// </summary>
		public static async Task SetAutocompleteData(this WebView2 webView, ObjectNames names)
		{
			await ExecuteEditorScriptAsync(webView, $"setAutocompleteData({BuildAutocompletePayload(names)});");
		}

		public static string BuildAutocompletePayload(ObjectNames names)
		{
			return JsonSerializer.Serialize(new
			{
				t = names.Tables,
				v = names.Views,
				f = names.Functions,
				p = names.Procedures
			}, JavaScriptStringOptions);
		}

		/// <summary>
		/// 에디터가 입력 중인 낱말(과 앞의 스키마)로 거른 자동완성 이름. 테스트와 진단용.
		/// </summary>
		public static async Task<List<string>> FindCompletions(this WebView2 webView, string prefix, string? schema = null)
		{
			var json = await ExecuteEditorScriptAsync(webView, $"findCompletions({ToJavaScriptString(prefix)}, {(schema == null ? "null" : ToJavaScriptString(schema))}).map(x => x.insertText);");
			return JsonSerializer.Deserialize<List<string>>(json) ?? [];
		}
	}
}
