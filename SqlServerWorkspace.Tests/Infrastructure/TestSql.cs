using Microsoft.Data.SqlClient;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;

using System.Text.RegularExpressions;

namespace SqlServerWorkspace.Tests.Infrastructure
{
	/// <summary>
	/// 통합 테스트용 SQL Server 접속 정보.
	/// 환경 변수 SSW_TEST_SQL에 master 접속 문자열을 넣으면 실제 서버를 대상으로 테스트한다.
	/// 예) Server=localhost,14333;User Id=sa;Password=...;TrustServerCertificate=True
	/// 비어 있으면 [SqlFact] 테스트는 건너뛴다. 운영 서버를 가리키지 않도록 주의한다(테스트가 DB를 만들고 지운다).
	/// </summary>
	public static partial class TestSql
	{
		public const string EnvironmentVariableName = "SSW_TEST_SQL";

		private static readonly Lazy<SqlConnectionStringBuilder?> LazyBuilder = new(() =>
		{
			var value = Environment.GetEnvironmentVariable(EnvironmentVariableName);
			if (string.IsNullOrWhiteSpace(value))
			{
				return null;
			}

			return new SqlConnectionStringBuilder(value)
			{
				TrustServerCertificate = true,
				InitialCatalog = "master"
			};
		});

		public static bool IsAvailable => LazyBuilder.Value != null;

		public static string SkipReason => $"환경 변수 {EnvironmentVariableName}가 없어 SQL Server 통합 테스트를 건너뜀";

		private static SqlConnectionStringBuilder Builder => LazyBuilder.Value ?? throw new InvalidOperationException(SkipReason);

		public static string Server => Builder.DataSource;
		public static string User => Builder.UserID;
		public static string Password => Builder.Password;

		/// <summary>
		/// 앱과 같은 방식(SQL 인증)으로 접속하는 SqlManager를 만든다.
		/// database를 주면 설정(Database)과 접속 DB(CurrentDatabase)를 둘 다 그 DB로 둔다.
		/// </summary>
		public static SqlManager CreateManager(string database = "")
		{
			return new SqlManager(AuthenticationType.SqlServerAuthentication, Server)
			{
				User = User,
				Password = Password,
				Database = database,
				CurrentDatabase = database
			};
		}

		public static string ConnectionString(string database = "master")
		{
			return new SqlConnectionStringBuilder(Builder.ConnectionString)
			{
				InitialCatalog = database
			}.ConnectionString;
		}

		/// <summary>
		/// GO 단위로 나눠 순서대로 실행한다. 테스트 데이터 준비용이라 단순한 분리만 한다.
		/// </summary>
		public static void ExecuteScript(string database, string script)
		{
			using var connection = new SqlConnection(ConnectionString(database));
			connection.Open();

			foreach (var batch in GoRegex().Split(script))
			{
				if (string.IsNullOrWhiteSpace(batch))
				{
					continue;
				}

				using var command = new SqlCommand(batch, connection);
				command.ExecuteNonQuery();
			}
		}

		public static object? Scalar(string database, string query)
		{
			using var connection = new SqlConnection(ConnectionString(database));
			connection.Open();
			using var command = new SqlCommand(query, connection);
			var result = command.ExecuteScalar();
			return result == DBNull.Value ? null : result;
		}

		public static List<object?[]> Rows(string database, string query)
		{
			using var connection = new SqlConnection(ConnectionString(database));
			connection.Open();
			using var command = new SqlCommand(query, connection);
			using var reader = command.ExecuteReader();

			var rows = new List<object?[]>();
			while (reader.Read())
			{
				var values = new object?[reader.FieldCount];
				for (int i = 0; i < reader.FieldCount; i++)
				{
					values[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
				}
				rows.Add(values);
			}
			return rows;
		}

		public static string CreateDatabase(string prefix = "ssw_t")
		{
			var name = $"{prefix}_{Guid.NewGuid():N}"[..Math.Min(prefix.Length + 13, 120)];
			ExecuteScript("master", $"CREATE DATABASE [{name}]");
			return name;
		}

		public static void DropDatabase(string name)
		{
			try
			{
				SqlConnection.ClearAllPools();
				ExecuteScript("master", $"IF DB_ID(N'{name}') IS NOT NULL BEGIN ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END");
			}
			catch
			{
				// 정리 실패가 테스트 실패로 이어지지 않게 한다.
			}
		}

		[GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
		private static partial Regex GoRegex();
	}

	/// <summary>
	/// 테스트 하나가 쓰고 버리는 임시 데이터베이스.
	/// </summary>
	public sealed class TempDatabase : IDisposable
	{
		public string Name { get; }

		public TempDatabase(string? script = null, string prefix = "ssw_t")
		{
			Name = TestSql.CreateDatabase(prefix);
			if (!string.IsNullOrWhiteSpace(script))
			{
				try
				{
					TestSql.ExecuteScript(Name, script);
				}
				catch
				{
					TestSql.DropDatabase(Name);
					throw;
				}
			}
		}

		public SqlManager Manager() => TestSql.CreateManager(Name);

		public void Execute(string script) => TestSql.ExecuteScript(Name, script);

		public object? Scalar(string query) => TestSql.Scalar(Name, query);

		public List<object?[]> Rows(string query) => TestSql.Rows(Name, query);

		public void Dispose() => TestSql.DropDatabase(Name);
	}

	public sealed class SqlFactAttribute : FactAttribute
	{
		public SqlFactAttribute()
		{
			if (!TestSql.IsAvailable)
			{
				Skip = TestSql.SkipReason;
			}
		}
	}

	public sealed class SqlTheoryAttribute : TheoryAttribute
	{
		public SqlTheoryAttribute()
		{
			if (!TestSql.IsAvailable)
			{
				Skip = TestSql.SkipReason;
			}
		}
	}
}
