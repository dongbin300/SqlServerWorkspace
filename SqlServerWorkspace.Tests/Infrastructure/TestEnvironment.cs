using System.IO;
using System.Runtime.CompilerServices;

namespace SqlServerWorkspace.Tests.Infrastructure
{
	/// <summary>
	/// 테스트 프로세스 전체 설정. AppPaths는 처음 쓰일 때 SSW_DATA_DIR을 읽으므로 그보다 먼저 임시 폴더를 지정한다.
	/// 이렇게 하면 테스트가 실제 connection.json/settings.json이나 사용자 WebView2 폴더를 건드리지 않는다.
	/// </summary>
	internal static class TestEnvironment
	{
		public static string DataDirectory { get; private set; } = string.Empty;

		[ModuleInitializer]
		internal static void Initialize()
		{
			var root = Path.Combine(Path.GetTempPath(), "ssw-tests");
			DataDirectory = Path.Combine(root, Environment.ProcessId.ToString());
			Directory.CreateDirectory(DataDirectory);
			Environment.SetEnvironmentVariable(AppPaths.DataDirectoryVariableName, DataDirectory);

			// 오래전 실행이 남긴 폴더만 정리한다(동시에 도는 다른 테스트 실행은 건드리지 않는다).
			try
			{
				foreach (var directory in Directory.GetDirectories(root))
				{
					if (directory != DataDirectory && Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow.AddDays(-1))
					{
						try { Directory.Delete(directory, true); } catch { }
					}
				}
			}
			catch
			{
			}
		}
	}
}
