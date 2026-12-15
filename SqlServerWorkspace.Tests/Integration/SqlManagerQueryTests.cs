using Microsoft.Data.SqlClient;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

namespace SqlServerWorkspace.Tests.Integration
{
	/// <summary>
	/// F5 실행(ExecuteMultipleQueries), Ctrl+S 저장(ExecuteScript), 접속/캐시.
	/// </summary>
	public class SqlManagerQueryTests
	{
		[SqlFact]
		public void MultipleResultSetsAndMessages()
		{
			using var db = new TempDatabase();

			var result = db.Manager().ExecuteMultipleQueries("PRINT N'시작'\r\nSELECT 1 AS a\r\nSELECT 'x' AS b, 2 AS c\r\nPRINT 'end'");

			Assert.False(result.HasError, result.ErrorMessage);
			Assert.Equal(2, result.Tables.Count);
			Assert.Equal(["시작", "end"], result.Messages);
			Assert.Equal(["b", "c"], result.Tables[1].Columns.Cast<System.Data.DataColumn>().Select(x => x.ColumnName));
		}

		[SqlFact]
		public void DuplicateAndEmptyColumnNames()
		{
			// 예전에는 SELECT * 조인처럼 이름이 겹치면 결과 전체가 오류였다.
			using var db = new TempDatabase();

			var result = db.Manager().ExecuteMultipleQueries("SELECT 1 AS id, 2 AS ID, 3 AS id, 4, 5");

			Assert.False(result.HasError, result.ErrorMessage);
			Assert.Equal(["id", "ID_2", "id_3", "Column4", "Column5"], result.Tables[0].Columns.Cast<System.Data.DataColumn>().Select(x => x.ColumnName));
			Assert.Equal([1, 2, 3, 4, 5], result.Tables[0].Rows[0].ItemArray);
		}

		[SqlFact]
		public void UdtColumnsAreReadAsBytes()
		{
			using var db = new TempDatabase("CREATE TABLE t (id INT, g GEOGRAPHY, h HIERARCHYID)\nGO\nINSERT t VALUES (1, geography::Point(1,2,4326), hierarchyid::Parse('/1/'))");

			var result = db.Manager().ExecuteMultipleQueries("SELECT * FROM t");

			Assert.False(result.HasError, result.ErrorMessage);
			Assert.IsType<byte[]>(result.Tables[0].Rows[0]["g"]);
			Assert.IsType<byte[]>(result.Tables[0].Rows[0]["h"]);
		}

		[SqlFact]
		public void GoBatches_RunOnSameConnection()
		{
			using var db = new TempDatabase();

			var result = db.Manager().ExecuteMultipleQueries("CREATE TABLE #tmp (a INT)\nGO\nINSERT #tmp VALUES (1)\nGO 3\nSELECT COUNT(*) AS n FROM #tmp");

			Assert.False(result.HasError, result.ErrorMessage);
			Assert.Equal(3, result.Tables.Single().Rows[0]["n"]);
		}

		[SqlFact]
		public void ErrorInLaterBatch_KeepsEarlierResultsAndNamesTheBatch()
		{
			using var db = new TempDatabase();

			var result = db.Manager().ExecuteMultipleQueries("SELECT 1 AS a\nPRINT 'before'\nGO\nSELECT * FROM no_such_table\nGO\nSELECT 3");

			Assert.True(result.HasError);
			Assert.StartsWith("[배치 2/3]", result.ErrorMessage);
			Assert.Single(result.Tables);
			Assert.Contains("before", result.Messages);
		}

		[SqlFact]
		public void RecordsAffected_AndEmptyScript()
		{
			using var db = new TempDatabase("CREATE TABLE t (a INT)");
			var manager = db.Manager();

			var result = manager.ExecuteMultipleQueries("INSERT t VALUES (1), (2)\nUPDATE t SET a = a + 1");
			Assert.Equal(4, result.RecordsAffected);
			Assert.False(result.HasTables);

			var empty = manager.ExecuteMultipleQueries("   \nGO\n");
			Assert.False(empty.HasError);
			Assert.False(empty.HasTables);
		}

		[SqlFact]
		public void ExecuteScript_SavesProcedureWithFollowingBatch()
		{
			using var db = new TempDatabase("CREATE PROCEDURE dbo.p AS SELECT 1");
			var manager = db.Manager();

			var result = manager.ExecuteScript("ALTER PROCEDURE dbo.p AS SELECT 2\r\nGO\r\nEXEC sp_addextendedproperty 'note', 'x', 'SCHEMA', 'dbo', 'PROCEDURE', 'p'");

			Assert.Equal(string.Empty, result);
			Assert.Equal(2, db.Scalar("EXEC dbo.p"));
			Assert.StartsWith("[배치 2/2]", manager.ExecuteScript("ALTER PROCEDURE dbo.p AS SELECT 3\nGO\nSELECT * FROM nope"));
			Assert.Equal(3, db.Scalar("EXEC dbo.p"));
		}

		[SqlFact]
		public void OpenTransaction_IsRolledBackAndReported()
		{
			// 예전에는 BEGIN TRAN만 실행하면 연결 풀에 트랜잭션이 열린 채 남아 잠금을 쥐고 있다가, 연결이 재사용될 때 조용히 롤백됐다.
			using var db = new TempDatabase("CREATE TABLE t (a INT)");
			var manager = db.Manager();

			var result = manager.ExecuteMultipleQueries("BEGIN TRAN\nINSERT t VALUES (1)\nSELECT COUNT(*) AS n FROM t");

			Assert.False(result.HasError, result.ErrorMessage);
			Assert.Equal(1, result.Tables.Single().Rows[0]["n"]);
			Assert.Equal(1, result.RolledBackTransactionCount);

			// 잠금이 남아 있지 않다(남아 있으면 1초 안에 읽지 못한다).
			Assert.Equal(0, db.Scalar("SET LOCK_TIMEOUT 1000; SELECT COUNT(*) FROM t"));

			// COMMIT까지 한 실행은 그대로 반영된다.
			var committed = manager.ExecuteMultipleQueries("BEGIN TRAN\nINSERT t VALUES (2)\nCOMMIT");
			Assert.Equal(0, committed.RolledBackTransactionCount);
			Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM t"));
		}

		[SqlFact]
		public void ErrorInsideTransaction_IsRolledBack()
		{
			using var db = new TempDatabase("CREATE TABLE t (a INT)");
			var manager = db.Manager();

			var result = manager.ExecuteMultipleQueries("BEGIN TRAN\nINSERT t VALUES (1)\nGO\nSELECT * FROM no_such_table");

			Assert.True(result.HasError);
			Assert.Equal(1, result.RolledBackTransactionCount);
			Assert.Equal(0, db.Scalar("SET LOCK_TIMEOUT 1000; SELECT COUNT(*) FROM t"));

			// 저장(ExecuteScript)도 같다. 롤백했다는 안내가 오류로 돌아온다.
			var saved = manager.ExecuteScript("BEGIN TRAN\nINSERT t VALUES (1)");
			Assert.Contains(SqlManager.OpenTransactionMessage, saved);
			Assert.Equal(0, db.Scalar("SET LOCK_TIMEOUT 1000; SELECT COUNT(*) FROM t"));
		}

		[SqlFact]
		public async Task LongQuery_CanBeCancelled()
		{
			using var db = new TempDatabase("CREATE TABLE t (a INT)");
			var manager = db.Manager();
			using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
			var stopwatch = System.Diagnostics.Stopwatch.StartNew();

			var result = await Task.Run(() => manager.ExecuteMultipleQueries("BEGIN TRAN\nINSERT t VALUES (1)\nWAITFOR DELAY '00:00:30'\nSELECT 1", cancellation.Token));

			Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"취소까지 {stopwatch.Elapsed}");
			Assert.True(result.IsCancelled);
			Assert.Equal(SqlManager.CancelledMessage, result.ErrorMessage);
			// 취소해도 열린 트랜잭션은 남지 않는다.
			Assert.Equal(1, result.RolledBackTransactionCount);
			Assert.Equal(0, db.Scalar("SET LOCK_TIMEOUT 1000; SELECT COUNT(*) FROM t"));

			using var scriptCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
			var scriptResult = await Task.Run(() => manager.ExecuteScript("WAITFOR DELAY '00:00:30'", scriptCancellation.Token));
			Assert.Equal(SqlManager.CancelledMessage, scriptResult);

			// 이미 취소된 토큰이면 실행하지 않는다.
			var skipped = manager.ExecuteMultipleQueries("INSERT t VALUES (9)", new CancellationToken(true));
			Assert.True(skipped.IsCancelled);
			Assert.Equal(0, db.Scalar("SELECT COUNT(*) FROM t"));
		}

		[Fact]
		public void UserCommands_HaveNoTimeout()
		{
			// 기본 30초 제한에 걸려 긴 스크립트가 중간에 끊기던 것을 없앴다(취소는 Alt+Break/Ctrl+Break, 탭 닫기).
			using var connection = new SqlConnection();
			using var command = SqlManager.CreateUserCommand("SELECT 1", connection);

			Assert.Equal(0, command.CommandTimeout);
		}

		[SqlFact]
		public void ForDatabase_IsolatesSameNamedObjectsInDifferentDatabases()
		{
			using var dev = new TempDatabase("CREATE TABLE t (v VARCHAR(10))\nGO\nINSERT t VALUES ('dev')");
			using var prod = new TempDatabase("CREATE TABLE t (v VARCHAR(10))\nGO\nINSERT t VALUES ('prod')");
			var connection = TestSql.CreateManager();

			var devManager = connection.ForDatabase(dev.Name);
			var prodManager = connection.ForDatabase(prod.Name);

			Assert.Equal("dev", devManager.Select("SELECT v FROM t").Rows[0]["v"]);
			Assert.Equal("prod", prodManager.Select("SELECT v FROM t").Rows[0]["v"]);
			Assert.Equal("dev", devManager.Select("SELECT v FROM t").Rows[0]["v"]);
		}

		[SqlFact]
		public void PasswordWithSpecialCharacters_CanConnect()
		{
			// 예전에는 접속 문자열을 이어 붙여 ';'나 '='가 든 비밀번호로는 접속할 수 없었다.
			var login = $"ssw_login_{Guid.NewGuid():N}"[..24];
			const string password = "Pa;ss=w'or\"d{1}!";
			TestSql.ExecuteScript("master", $"CREATE LOGIN [{login}] WITH PASSWORD = N'{password.Replace("'", "''")}', CHECK_POLICY = OFF");
			try
			{
				var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, TestSql.Server) { User = login, Password = password };

				Assert.Equal(login, manager.Scalar("SELECT SUSER_NAME()"));
				Assert.Equal(SqlManager.ApplicationName, manager.Scalar("SELECT APP_NAME()"));
			}
			finally
			{
				SqlConnection.ClearAllPools();
				TestSql.ExecuteScript("master", $"DROP LOGIN [{login}]");
			}
		}

		[SqlFact]
		public void Cache_IsPerDatabaseAndInvalidatable()
		{
			using var a = new TempDatabase("CREATE TABLE ta (id INT)");
			using var b = new TempDatabase("CREATE TABLE tb (id INT)");
			var connection = TestSql.CreateManager();
			connection.Id = $"cache_{Guid.NewGuid():N}";

			var managerA = connection.ForDatabase(a.Name);
			var managerB = connection.ForDatabase(b.Name);

			Assert.Equal(["ta"], Cache.GetObjectNames(managerA).Tables);
			Assert.Equal(["tb"], Cache.GetObjectNames(managerB).Tables);

			a.Execute("CREATE TABLE ta2 (id INT)");
			Assert.Equal(["ta"], Cache.GetObjectNames(managerA).Tables);

			Cache.Invalidate(managerA);
			Assert.Equal(["ta", "ta2"], Cache.GetObjectNames(managerA).Tables);

			b.Execute("CREATE TABLE tb2 (id INT)");
			Cache.InvalidateConnection(connection.Id);
			Assert.Equal(["tb", "tb2"], Cache.GetObjectNames(managerB).Tables);
		}

		[SqlFact]
		public void Select_DisposesAndThrowsOnBadQuery()
		{
			using var db = new TempDatabase();
			var manager = db.Manager();

			Assert.ThrowsAny<SqlException>(() => manager.Select("SELECT * FROM nope"));
			Assert.NotEqual(string.Empty, manager.Execute("SELECT * FROM nope"));
			Assert.Equal(1, manager.Select("SELECT @p AS v", new SqlParameter("@p", 1)).Rows[0]["v"]);
		}
	}
}
