using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

using System.IO;
using System.Text.Json;

namespace SqlServerWorkspace.Tests.Unit
{
	public class PasswordProtectorTests
	{
		[Theory]
		[InlineData("p@ss;word=1")]
		[InlineData("한글 비밀번호")]
		[InlineData("dpapi:looks-like-prefix")]
		public void ProtectUnprotect_RoundTrips(string password)
		{
			var stored = PasswordProtector.Protect(password);

			Assert.StartsWith(PasswordProtector.Prefix, stored);
			Assert.DoesNotContain(password, stored);
			Assert.Equal(password, PasswordProtector.Unprotect(stored, out var failed));
			Assert.False(failed);
		}

		[Fact]
		public void Empty_StaysEmpty()
		{
			Assert.Equal(string.Empty, PasswordProtector.Protect(string.Empty));
			Assert.Equal(string.Empty, PasswordProtector.Unprotect(null, out var failed));
			Assert.False(failed);
		}

		[Fact]
		public void LegacyPlainText_IsReadAsIs()
		{
			Assert.Equal("old-plain", PasswordProtector.Unprotect("old-plain", out var failed));
			Assert.False(failed);
		}

		[Theory]
		[InlineData("dpapi:not base64!!")]
		[InlineData("dpapi:AAAAAAAAAAAAAAAAAAAAAA==")]
		public void Unreadable_ReportsFailure(string stored)
		{
			Assert.Equal(string.Empty, PasswordProtector.Unprotect(stored, out var failed));
			Assert.True(failed);
		}

		[Fact]
		public void Json_StoresEncryptedPasswordAndReadsItBack()
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "s") { User = "u", Password = "secret;1" };

			var json = JsonSerializer.Serialize(manager);
			var restored = JsonSerializer.Deserialize<SqlManager>(json)!;

			Assert.DoesNotContain("secret", json);
			Assert.Contains("\"Password\":\"dpapi:", json);
			Assert.Equal("secret;1", restored.Password);
			Assert.False(restored.IsPasswordUnreadable);
			Assert.False(restored.HasLegacyPlainPassword);
		}

		[Fact]
		public void LoadConnectionInfo_MigratesPlainPasswordsAndReportsUnreadableOnes()
		{
			WpfApp.Run(() =>
			{
				try
				{
					File.WriteAllText(AppPaths.ConnectionFile, """
						[
						  {"AuthenticationType":2,"Server":"legacy","User":"u","Password":"plain-secret","Database":"db"},
						  {"AuthenticationType":2,"Server":"other-pc","User":"u","Password":"dpapi:AAAAAAAAAAAAAAAAAAAAAA==","Database":"db"}
						]
						""");

					ResourceManager.LoadConnectionInfo();

					Assert.Equal("plain-secret", ResourceManager.Connections[0].Password);
					Assert.True(ResourceManager.Connections[1].IsPasswordUnreadable);
					Assert.Contains(ResourceManager.LoadErrors, x => x.Contains("other-pc") && x.Contains("Edit Connection"));

					// 평문이 남아 있던 파일은 읽자마자 암호화해 다시 저장된다.
					var saved = File.ReadAllText(AppPaths.ConnectionFile);
					Assert.DoesNotContain("plain-secret", saved);

					ResourceManager.LoadConnectionInfo();
					Assert.Equal("plain-secret", ResourceManager.Connections[0].Password);
				}
				finally
				{
					ResourceManager.RootNodes.Clear();
					ResourceManager.Connections.Clear();
					ResourceManager.LoadErrors.Clear();
					File.Delete(AppPaths.ConnectionFile);
				}
			});
		}

		[Fact]
		public void UnreadablePassword_IsKeptUntilReplaced()
		{
			// 예전에는 풀지 못한 비밀번호를 빈 문자열로 다시 저장해, 다른 Windows 계정으로 한 번 실행하면 원래 계정의 비밀번호가 지워졌다.
			const string stored = "dpapi:AAAAAAAAAAAAAAAAAAAAAA==";
			var manager = JsonSerializer.Deserialize<SqlManager>($$"""{"AuthenticationType":2,"Server":"s","User":"u","Password":"{{stored}}"}""")!;

			Assert.True(manager.IsPasswordUnreadable);
			Assert.Equal(string.Empty, manager.Password);
			Assert.Contains($"\"Password\":\"{stored}\"", JsonSerializer.Serialize(manager));

			manager.Password = "new";

			Assert.False(manager.IsPasswordUnreadable);
			var json = JsonSerializer.Serialize(manager);
			Assert.DoesNotContain(stored, json);
			Assert.Equal("new", JsonSerializer.Deserialize<SqlManager>(json)!.Password);
		}

		[Fact]
		public void UpdateConnection_KeepsIdOnlyForSameServerAndAccount()
		{
			WpfApp.Run(() =>
			{
				try
				{
					var connection = new SqlManager(AuthenticationType.SqlServerAuthentication, "a") { User = "u", Database = "db" };
					ResourceManager.AddConnection(connection);
					var id = connection.Id;

					// DB 목록/비밀번호만 바꾸면 같은 서버라 Id를 유지한다(열린 탭을 그대로 다시 찾는다).
					Assert.True(ResourceManager.UpdateConnection(connection, AuthenticationType.SqlServerAuthentication, "A", "db2", "u", "new"));
					Assert.Equal(id, connection.Id);
					Assert.Equal("new", connection.Password);

					// 서버나 계정이 바뀌면 새 Id. 예전에는 Id를 유지해서 예전 서버로 열린 탭이 그대로 다시 열렸다.
					Assert.False(ResourceManager.UpdateConnection(connection, AuthenticationType.SqlServerAuthentication, "b", "db2", "u", "new"));
					Assert.NotEqual(id, connection.Id);
					var secondId = connection.Id;
					Assert.False(ResourceManager.UpdateConnection(connection, AuthenticationType.SqlServerAuthentication, "b", "db2", "other", "new"));
					Assert.NotEqual(secondId, connection.Id);
					Assert.Equal(TreePath.Root(connection.Id), connection.Nodes.Single().Path);
				}
				finally
				{
					ResourceManager.RootNodes.Clear();
					ResourceManager.Connections.Clear();
					File.Delete(AppPaths.ConnectionFile);
				}
			});
		}

		[Fact]
		public void UpdateConnection_WithoutNewPassword_KeepsUnreadableStoredPassword()
		{
			WpfApp.Run(() =>
			{
				try
				{
					const string stored = "dpapi:AAAAAAAAAAAAAAAAAAAAAA==";
					File.WriteAllText(AppPaths.ConnectionFile, $$"""[{"AuthenticationType":2,"Server":"other-pc","User":"u","Password":"{{stored}}","Database":"db"}]""");
					ResourceManager.LoadConnectionInfo();
					var connection = ResourceManager.Connections.Single();

					// 편집 창은 풀지 못한 비밀번호를 빈 칸으로 보여 준다. 비밀번호를 안 고치고 DB만 바꿔도 저장 값이 지워지면 안 된다.
					ResourceManager.UpdateConnection(connection, AuthenticationType.SqlServerAuthentication, "other-pc", "db2", "u", string.Empty);

					Assert.Contains(stored, File.ReadAllText(AppPaths.ConnectionFile));
					Assert.Contains("db2", File.ReadAllText(AppPaths.ConnectionFile));
				}
				finally
				{
					ResourceManager.RootNodes.Clear();
					ResourceManager.Connections.Clear();
					ResourceManager.LoadErrors.Clear();
					File.Delete(AppPaths.ConnectionFile);
				}
			});
		}
	}
}
