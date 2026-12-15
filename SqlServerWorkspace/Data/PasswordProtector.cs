using System.Security.Cryptography;
using System.Text;

namespace SqlServerWorkspace.Data
{
	/// <summary>
	/// connection.json에 넣는 비밀번호를 Windows DPAPI(현재 사용자 범위)로 암호화한다.
	/// 예전에는 평문으로 저장되어 실행 폴더를 복사하거나 공유하면 운영 DB 비밀번호까지 그대로 노출됐다.
	/// 같은 PC의 같은 Windows 계정에서만 풀 수 있으므로, 다른 PC로 옮긴 파일은 비밀번호만 다시 입력하면 된다.
	/// </summary>
	public static class PasswordProtector
	{
		public const string Prefix = "dpapi:";

		private static readonly byte[] Entropy = "SqlServerWorkspace.ConnectionPassword"u8.ToArray();

		public static bool IsProtected(string? stored) => stored?.StartsWith(Prefix, StringComparison.Ordinal) == true;

		public static string Protect(string? plainText)
		{
			if (string.IsNullOrEmpty(plainText))
			{
				return string.Empty;
			}

			var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, DataProtectionScope.CurrentUser);
			return Prefix + Convert.ToBase64String(encrypted);
		}

		/// <summary>
		/// 저장된 값을 평문으로 되돌린다. 접두사가 없으면 예전 평문 값으로 보고 그대로 돌려준다.
		/// </summary>
		/// <param name="failed">이 PC/계정에서 풀 수 없으면 true(빈 문자열을 돌려준다).</param>
		public static string Unprotect(string? stored, out bool failed)
		{
			failed = false;

			if (string.IsNullOrEmpty(stored))
			{
				return string.Empty;
			}

			if (!IsProtected(stored))
			{
				return stored;
			}

			try
			{
				var decrypted = ProtectedData.Unprotect(Convert.FromBase64String(stored[Prefix.Length..]), Entropy, DataProtectionScope.CurrentUser);
				return Encoding.UTF8.GetString(decrypted);
			}
			catch (Exception ex) when (ex is CryptographicException or FormatException)
			{
				failed = true;
				return string.Empty;
			}
		}
	}
}
