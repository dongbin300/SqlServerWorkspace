using System.IO;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 설정 파일과 WebView2 데이터 폴더의 위치를 한곳에서 결정한다.
	/// 작업 디렉터리(CWD)는 실행 방식(탐색기 실행, dotnet run, 바로가기 등)에 따라 달라지므로
	/// 실행 파일이 있는 디렉터리를 기준으로 삼는다.
	/// 환경 변수 SSW_DATA_DIR을 주면 그 폴더를 대신 쓴다. 실제 연결 정보를 건드리지 않고 시험해 볼 때 쓴다.
	/// </summary>
	public static class AppPaths
	{
		public const string DataDirectoryVariableName = "SSW_DATA_DIR";

		private static readonly string? OverrideDirectory = ResolveOverrideDirectory();

		public static string DataDirectory { get; } = OverrideDirectory ?? AppContext.BaseDirectory;

		public static string ConnectionFile { get; } = Path.Combine(DataDirectory, "connection.json");
		public static string SettingsFile { get; } = Path.Combine(DataDirectory, "settings.json");
		public static string CrashLogFile { get; } = Path.Combine(DataDirectory, "crash.log");
		public static string ResourcesDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "Resources");
		public static string MonacoHtmlFile { get; } = Path.Combine(ResourcesDirectory, "monaco.html");

		public static string WebViewRootDirectory { get; } = OverrideDirectory != null
			? Path.Combine(OverrideDirectory, "WebView2")
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SqlServerWorkspace", "WebView2");

		private static string? ResolveOverrideDirectory()
		{
			var value = Environment.GetEnvironmentVariable(DataDirectoryVariableName);
			if (string.IsNullOrWhiteSpace(value))
			{
				return null;
			}

			try
			{
				var fullPath = Path.GetFullPath(value);
				Directory.CreateDirectory(fullPath);
				return fullPath;
			}
			catch
			{
				return null;
			}
		}

		/// <summary>
		/// 이전 버전은 CWD 기준 상대 경로에 설정을 저장했다.
		/// 실행 디렉터리에는 없고 CWD에만 파일이 있으면 한 번 옮겨온다.
		/// </summary>
		public static void MigrateLegacyFiles()
		{
			if (OverrideDirectory != null)
			{
				// 분리된 폴더를 쓰는 중에는 다른 위치의 실제 설정을 끌어오지 않는다.
				return;
			}

			MigrateLegacyFile("connection.json", ConnectionFile);
			MigrateLegacyFile("settings.json", SettingsFile);
		}

		private static void MigrateLegacyFile(string fileName, string destination)
		{
			try
			{
				var legacyPath = Path.GetFullPath(fileName);

				if (string.Equals(legacyPath, destination, StringComparison.OrdinalIgnoreCase))
				{
					return;
				}

				if (File.Exists(destination) || !File.Exists(legacyPath))
				{
					return;
				}

				File.Copy(legacyPath, destination);
			}
			catch
			{
				// 이관 실패는 치명적이지 않다. 새 파일로 시작한다.
			}
		}
	}
}
