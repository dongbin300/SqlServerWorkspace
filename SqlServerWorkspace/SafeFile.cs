using System.IO;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 같은 설정 파일을 여러 인스턴스가 동시에 다룰 수 있으므로
	/// 읽기/쓰기 충돌을 예외로 터뜨리지 않고 재시도한다.
	/// </summary>
	public static class SafeFile
	{
		private const int RetryCount = 5;
		private const int RetryDelayMilliseconds = 60;

		/// <summary>
		/// 실패 시 예외 대신 null을 반환한다.
		/// </summary>
		public static string? TryReadAllText(string path)
		{
			for (int i = 0; i < RetryCount; i++)
			{
				try
				{
					if (!File.Exists(path))
					{
						return null;
					}

					// 다른 인스턴스가 쓰는 중일 수 있으므로 공유 모드를 최대한 열어둔다.
					using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					using var reader = new StreamReader(stream);

					return reader.ReadToEnd();
				}
				catch (IOException)
				{
					Thread.Sleep(RetryDelayMilliseconds);
				}
				catch (UnauthorizedAccessException)
				{
					Thread.Sleep(RetryDelayMilliseconds);
				}
			}

			return null;
		}

		/// <summary>
		/// 임시 파일에 먼저 쓰고 교체한다. 쓰는 도중 프로세스가 죽어도 원본이 깨지지 않는다.
		/// </summary>
		public static bool TryWriteAllText(string path, string contents, out string error)
		{
			error = string.Empty;

			// 인스턴스마다 다른 임시 파일을 써야 서로 덮어쓰지 않는다.
			var temporaryPath = $"{path}.{Environment.ProcessId}.tmp";

			for (int i = 0; i < RetryCount; i++)
			{
				try
				{
					File.WriteAllText(temporaryPath, contents);
					File.Move(temporaryPath, path, true);

					return true;
				}
				catch (Exception ex)
				{
					error = ex.Message;
					Thread.Sleep(RetryDelayMilliseconds);
				}
			}

			try
			{
				if (File.Exists(temporaryPath))
				{
					File.Delete(temporaryPath);
				}
			}
			catch
			{
				// 임시 파일 정리 실패는 무시한다.
			}

			return false;
		}
	}
}
