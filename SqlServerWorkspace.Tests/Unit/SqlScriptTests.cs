using SqlServerWorkspace.Data;

namespace SqlServerWorkspace.Tests.Unit
{
	public class SqlScriptTests
	{
		#region FindObjectHeader / ToAlterStatement
		[Theory]
		[InlineData("CREATE PROCEDURE dbo.usp_x AS SELECT 1", "PROCEDURE", "dbo.usp_x")]
		[InlineData("create proc usp_x\nas select 1", "PROCEDURE", "usp_x")]
		[InlineData("CREATE   PROCEDURE   [dbo].[usp x]  @a INT AS SELECT @a", "PROCEDURE", "[dbo].[usp x]")]
		[InlineData("CREATE FUNCTION dbo.f(@a INT) RETURNS INT AS BEGIN RETURN @a END", "FUNCTION", "dbo.f")]
		[InlineData("CREATE VIEW [v] AS SELECT 1 AS a", "VIEW", "[v]")]
		[InlineData("CREATE TRIGGER trg ON t AFTER INSERT AS SELECT 1", "TRIGGER", "trg")]
		[InlineData("-- comment\r\n/* block /* nested */ still */\r\nCREATE PROCEDURE p AS SELECT 1", "PROCEDURE", "p")]
		[InlineData("CREATE PROCEDURE \"dbo\".\"p\" AS SELECT 1", "PROCEDURE", "\"dbo\".\"p\"")]
		[InlineData("CREATE PROCEDURE dbo . p AS SELECT 1", "PROCEDURE", "dbo . p")]
		public void FindObjectHeader_FindsKindAndName(string sql, string kind, string rawName)
		{
			var header = SqlScript.FindObjectHeader(sql);

			Assert.NotNull(header);
			Assert.Equal(kind, header.ObjectKind);
			Assert.Equal(rawName, header.RawName);
		}

		[Theory]
		[InlineData("SELECT 1")]
		[InlineData("")]
		[InlineData("-- CREATE PROCEDURE p AS SELECT 1")]
		[InlineData("CREATE TABLE t (a INT)")]
		[InlineData("CREATE OR REPLACE PROCEDURE p AS SELECT 1")]
		public void FindObjectHeader_NoProgrammableHeader(string sql)
		{
			Assert.Null(SqlScript.FindObjectHeader(sql));
		}

		[Fact]
		public void FindObjectHeader_CreateOrAlter()
		{
			var header = SqlScript.FindObjectHeader("CREATE OR ALTER PROCEDURE p AS SELECT 1");

			Assert.NotNull(header);
			Assert.True(header.IsCreateOrAlter);
			Assert.False(header.IsAlter);
		}

		[Theory]
		[InlineData("CREATE PROCEDURE p AS SELECT 1", "ALTER PROCEDURE p AS SELECT 1")]
		[InlineData("create proc p as select 1", "ALTER proc p as select 1")]
		[InlineData("CREATE VIEW v AS SELECT 1 AS a", "ALTER VIEW v AS SELECT 1 AS a")]
		[InlineData("CREATE FUNCTION f() RETURNS INT AS BEGIN RETURN 1 END", "ALTER FUNCTION f() RETURNS INT AS BEGIN RETURN 1 END")]
		[InlineData("/* create procedure in comment */\nCREATE PROCEDURE p AS SELECT 1", "/* create procedure in comment */\nALTER PROCEDURE p AS SELECT 1")]
		public void ToAlterStatement_ChangesOnlyTheHeader(string definition, string expected)
		{
			Assert.Equal(expected, SqlScript.ToAlterStatement(definition));
		}

		[Fact]
		public void ToAlterStatement_KeepsBodyStringsAndComments()
		{
			// 예전 정규식은 본문의 동적 SQL 문자열과 주석까지 ALTER로 바꿔, 저장하면 본문이 바뀌었다.
			var definition = "CREATE PROCEDURE dbo.gen AS\r\n-- create procedure 예시\r\nDECLARE @sql NVARCHAR(MAX) = N'CREATE PROCEDURE dbo.child AS SELECT 1'\r\nEXEC (@sql)";

			var altered = SqlScript.ToAlterStatement(definition);

			Assert.StartsWith("ALTER PROCEDURE dbo.gen AS", altered);
			Assert.Contains("-- create procedure 예시", altered);
			Assert.Contains("N'CREATE PROCEDURE dbo.child AS SELECT 1'", altered);
		}

		[Theory]
		[InlineData("CREATE OR ALTER PROCEDURE p AS SELECT 1")]
		[InlineData("ALTER PROCEDURE p AS SELECT 1")]
		[InlineData("SELECT 'not a definition'")]
		[InlineData("")]
		public void ToAlterStatement_LeavesOtherTextAlone(string text)
		{
			Assert.Equal(text, SqlScript.ToAlterStatement(text));
		}

		[Theory]
		[InlineData("CREATE PROCEDURE dbo.usp_a AS SELECT 1", "CREATE PROCEDURE [dbo].[usp_b] AS SELECT 1")]
		[InlineData("create proc usp_a as select 1", "create proc [dbo].[usp_b] as select 1")]
		[InlineData("ALTER PROCEDURE [dbo].[usp_a] AS SELECT 1", "CREATE PROCEDURE [dbo].[usp_b] AS SELECT 1")]
		// 복제는 항상 CREATE로 만든다. CREATE OR ALTER면 같은 이름의 개체를 조용히 덮어쓴다.
		[InlineData("CREATE OR ALTER PROCEDURE usp_a AS SELECT 1", "CREATE PROCEDURE [dbo].[usp_b] AS SELECT 1")]
		[InlineData("-- head\nCREATE FUNCTION dbo.usp_a(@x INT) RETURNS INT AS BEGIN RETURN @x END", "-- head\nCREATE FUNCTION [dbo].[usp_b](@x INT) RETURNS INT AS BEGIN RETURN @x END")]
		public void ReplaceObjectName(string definition, string expected)
		{
			Assert.Equal(expected, SqlScript.ReplaceObjectName(definition, new SqlObjectName("dbo", "usp_b")));
		}

		[Fact]
		public void ReplaceObjectName_KeepsBodyReferencesToTheOldName()
		{
			var definition = "CREATE PROCEDURE dbo.usp_a AS\nEXEC dbo.usp_a -- 재귀 호출\nSELECT 'usp_a'";

			var replaced = SqlScript.ReplaceObjectName(definition, new SqlObjectName("dbo", "usp_b"));

			Assert.Equal("CREATE PROCEDURE [dbo].[usp_b] AS\nEXEC dbo.usp_a -- 재귀 호출\nSELECT 'usp_a'", replaced);
		}

		[Fact]
		public void ReplaceObjectName_WithoutHeader_ReturnsNull()
		{
			Assert.Null(SqlScript.ReplaceObjectName("SELECT 1", new SqlObjectName("dbo", "x")));
		}
		#endregion

		#region SplitBatches
		[Fact]
		public void SplitBatches_OnGoLines()
		{
			var batches = SqlScript.SplitBatches("CREATE TABLE x (a INT)\r\nGO\r\nINSERT x VALUES (1)\r\n  go  \r\nSELECT * FROM x");

			Assert.Equal(3, batches.Count);
			Assert.StartsWith("CREATE TABLE x", batches[0]);
			Assert.StartsWith("INSERT x", batches[1]);
			Assert.StartsWith("SELECT * FROM x", batches[2]);
		}

		[Fact]
		public void SplitBatches_GoWithCount_RepeatsBatch()
		{
			var batches = SqlScript.SplitBatches("INSERT t DEFAULT VALUES\nGO 3\nSELECT 1");

			Assert.Equal(4, batches.Count);
			Assert.Equal(3, batches.Count(x => x.StartsWith("INSERT")));
		}

		[Fact]
		public void SplitBatches_GoWithTrailingComment()
		{
			Assert.Equal(2, SqlScript.SplitBatches("SELECT 1\nGO -- 끝\nSELECT 2").Count);
		}

		[Theory]
		[InlineData("SELECT 'a\nGO\nb'")]
		[InlineData("SELECT 1 /*\nGO\n*/")]
		[InlineData("SELECT 1 -- GO\n")]
		[InlineData("SELECT [a\nGO\nb] FROM t")]
		[InlineData("GOTO done\ndone:\nSELECT 1")]
		[InlineData("SELECT 1 AS GO")]
		[InlineData("SELECT 1 /* nested /* \nGO\n */ still comment \nGO\n */")]
		public void SplitBatches_IgnoresGoInsideStringsCommentsAndIdentifiers(string script)
		{
			Assert.Single(SqlScript.SplitBatches(script));
		}

		[Theory]
		[InlineData("")]
		[InlineData("GO")]
		[InlineData("\nGO\n\nGO\n")]
		[InlineData("   ")]
		public void SplitBatches_DropsEmptyBatches(string script)
		{
			Assert.Empty(SqlScript.SplitBatches(script));
		}

		[Fact]
		public void SplitBatches_TrailingGo()
		{
			var batches = SqlScript.SplitBatches("SELECT 1\nGO");

			Assert.Single(batches);
			Assert.Equal("SELECT 1\n", batches[0]);
		}
		#endregion

		#region NormalizeNewLines / StripComments
		[Theory]
		[InlineData("a\nb", "a\r\nb")]
		[InlineData("a\rb", "a\r\nb")]
		[InlineData("a\r\nb", "a\r\nb")]
		[InlineData("a\r\n\nb\r", "a\r\n\r\nb\r\n")]
		[InlineData("", "")]
		public void NormalizeNewLines(string input, string expected)
		{
			Assert.Equal(expected, SqlScript.NormalizeNewLines(input));
			// 두 번 적용해도 CR이 겹치지 않는다(예전 Replace("\n","\r\n")는 \r\r\n을 만들었다).
			Assert.Equal(expected, SqlScript.NormalizeNewLines(SqlScript.NormalizeNewLines(input)));
		}

		[Fact]
		public void StripComments_RemovesCommentsButKeepsStrings()
		{
			var sql = "SELECT a -- don't count this\nFROM t /* or /* nested */ this */ WHERE s = '-- not a comment' AND [x--y] = 1";

			var stripped = SqlScript.StripComments(sql);

			Assert.DoesNotContain("don't count", stripped);
			Assert.DoesNotContain("nested", stripped);
			Assert.Contains("'-- not a comment'", stripped);
			Assert.Contains("[x--y]", stripped);
			Assert.Contains("FROM t", stripped);
		}
		#endregion

		#region FindEditableTable
		[Theory]
		[InlineData("SELECT * FROM users", "", "users", "", "")]
		[InlineData("SELECT TOP (1000) * FROM [dbo].[order detail] WHERE a = 1", "dbo", "order detail", "", "")]
		[InlineData("select top 10 percent with ties id, name from sales.orders order by id", "sales", "orders", "", "")]
		[InlineData("-- FROM fake\nSELECT o.id, o.s FROM real_table AS o WHERE o.s = 'FROM fake2'", "", "real_table", "", "")]
		[InlineData("SELECT o.* FROM real_table o", "", "real_table", "", "")]
		[InlineData("SELECT DISTINCT [id], [name] AS [name], amount 'amount' FROM t WITH (NOLOCK)", "", "t", "", "")]
		[InlineData("SELECT * FROM t (NOLOCK) WHERE id IN (SELECT id FROM u UNION SELECT id FROM v) ORDER BY 1, 2;", "", "t", "", "")]
		[InlineData("SELECT * FROM t x (NOLOCK) WHERE EXISTS (SELECT 1 FROM u WHERE u.id = x.id) ORDER BY x.id OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY", "", "t", "", "")]
		[InlineData("SELECT * FROM t WHERE CASE WHEN a = 1 THEN 1 ELSE 0 END = 1 OPTION (RECOMPILE)", "", "t", "", "")]
		[InlineData("SELECT * FROM OtherDb.dbo.t", "dbo", "t", "OtherDb", "")]
		[InlineData("SELECT * FROM OtherDb..t", "", "t", "OtherDb", "")]
		[InlineData("SELECT * FROM [srv].[db].[dbo].[t]", "dbo", "t", "db", "srv")]
		[InlineData("SELECT 컬럼 FROM 테이블\nGO\n", "", "테이블", "", "")]
		public void FindEditableTable_SimpleSingleTableSelect(string query, string schema, string name, string database, string server)
		{
			var table = SqlScript.FindEditableTable(query, out var reason);

			Assert.NotNull(table);
			Assert.Equal(string.Empty, reason);
			Assert.Equal(new SqlObjectName(schema, name), table.Name);
			Assert.Equal(database, table.Database);
			Assert.Equal(server, table.Server);
		}

		[Theory]
		// 예전에는 첫 FROM을 저장 대상으로 삼아, 아래 결과를 고쳐 저장하면 엉뚱한 행이 바뀌었다.
		[InlineData("SELECT 1")]
		[InlineData("SELECT * FROM (SELECT 1 AS a) x")]
		[InlineData("EXEC usp_x")]
		[InlineData("DELETE FROM t WHERE 1=0")]
		[InlineData("WITH c AS (SELECT * FROM t) SELECT * FROM c")]
		[InlineData("SELECT *, (SELECT COUNT(*) FROM u) AS cnt FROM t")]
		[InlineData("SELECT * FROM t UNION ALL SELECT * FROM u")]
		[InlineData("SELECT * FROM t JOIN u ON t.id = u.id")]
		[InlineData("SELECT t.* FROM t LEFT OUTER JOIN u ON t.id = u.id")]
		[InlineData("SELECT * FROM t, u")]
		[InlineData("SELECT * FROM t CROSS APPLY dbo.fn(t.id) f")]
		[InlineData("SELECT * FROM t WHERE id = 1 SELECT * FROM u")]
		[InlineData("SELECT * FROM t; DELETE FROM u")]
		[InlineData("SELECT * FROM t\nGO\nSELECT * FROM u")]
		[InlineData("INSERT INTO log VALUES (1)\nSELECT * FROM t")]
		[InlineData("SELECT * INTO t2 FROM t")]
		[InlineData("SELECT * FROM t FOR JSON AUTO")]
		[InlineData("SELECT * FROM @tv")]
		[InlineData("SELECT * FROM #tmp")]
		[InlineData("SELECT * FROM [#tmp]")]
		// 식이나 다른 이름으로 고른 컬럼은 실제 컬럼과 어긋난다(예: 키를 하나 밀어 다른 행을 수정).
		[InlineData("SELECT id + 1 AS id, name FROM t")]
		[InlineData("SELECT name AS id, id AS name FROM t")]
		[InlineData("SELECT id, name n FROM t")]
		[InlineData("SELECT id, UPPER(name) AS name FROM t")]
		[InlineData("SELECT id, name = other FROM t")]
		[InlineData("SELECT id, 1 FROM t")]
		[InlineData("SELECT id, N'x' FROM t")]
		[InlineData("SELECT @x = id FROM t")]
		// 묶은 결과(ROLLUP 소계 행은 실제 키를 담는다)는 행이 테이블 행과 1:1이 아니다.
		[InlineData("SELECT id FROM t GROUP BY id")]
		[InlineData("SELECT id FROM t WHERE id > 0 GROUP BY ROLLUP (id)")]
		[InlineData("SELECT id FROM t HAVING COUNT(*) > 0")]
		// 값이나 겹친 이름은 앱이 이름을 지어 붙여(Column2, id_2) 같은 이름의 실제 컬럼과 섞일 수 있다.
		[InlineData("SELECT id, NULL FROM t")]
		[InlineData("SELECT id, CURRENT_TIMESTAMP FROM t")]
		[InlineData("SELECT id, $5 FROM t")]
		[InlineData("SELECT id, @x FROM t")]
		[InlineData("SELECT id, id FROM t")]
		[InlineData("SELECT t.id, ID FROM t")]
		[InlineData("SELECT *, id FROM t")]
		[InlineData("SELECT t.*, id FROM t")]
		[InlineData("")]
		public void FindEditableTable_RejectsEverythingElse(string query)
		{
			Assert.Null(SqlScript.FindEditableTable(query, out var reason));
			Assert.NotEqual(string.Empty, reason);
		}
		#endregion

		#region Editor Script / Save Validation
		[Fact]
		public void ToAlterStatement_FixesStaleNameLeftBySpRename()
		{
			// sp_rename(SSMS 이름 바꾸기 포함)은 정의문 머리에 옛 이름을 남긴다. 그대로 저장하면 옛 이름으로 ALTER가 나갔다.
			var definition = "CREATE PROCEDURE [dbo].[usp_old] AS SELECT 'usp_old'";

			Assert.Equal("ALTER PROCEDURE [dbo].[usp_new] AS SELECT 'usp_old'", SqlScript.ToAlterStatement(definition, new SqlObjectName("dbo", "usp_new")));
			// 이름이 같고 스키마가 적혀 있으면 머리 모양(dbo.x, 대소문자)은 그대로 둔다.
			Assert.Equal("ALTER PROCEDURE dbo.USP_NEW AS SELECT 1", SqlScript.ToAlterStatement("CREATE PROCEDURE dbo.USP_NEW AS SELECT 1", new SqlObjectName("dbo", "usp_new")));
			// 스키마가 없으면 실제 스키마를 붙인다. 스키마 없는 ALTER는 접속 사용자의 기본 스키마(sales 등)의 같은 이름 개체를 바꿨다.
			Assert.Equal("ALTER PROCEDURE [dbo].[usp_new] AS SELECT 1", SqlScript.ToAlterStatement("CREATE PROCEDURE usp_new AS SELECT 1", new SqlObjectName("dbo", "usp_new")));
			Assert.Equal("ALTER PROCEDURE [sales].[usp_new] AS SELECT 1", SqlScript.ToAlterStatement("CREATE PROCEDURE usp_new AS SELECT 1", new SqlObjectName("sales", "usp_new")));
		}

		[Theory]
		[InlineData("CREATE PROCEDURE dbo.usp_a AS SELECT 1", "ALTER PROCEDURE [dbo].[usp_b] AS SELECT 1")]
		[InlineData("ALTER PROCEDURE dbo.usp_a AS SELECT 1", "ALTER PROCEDURE [dbo].[usp_b] AS SELECT 1")]
		[InlineData("CREATE OR ALTER VIEW usp_a AS SELECT 1 AS a", "CREATE OR ALTER VIEW [dbo].[usp_b] AS SELECT 1 AS a")]
		public void ReplaceObjectName_AsAlter(string definition, string expected)
		{
			Assert.Equal(expected, SqlScript.ReplaceObjectName(definition, new SqlObjectName("dbo", "usp_b"), asAlter: true));
		}

		[Fact]
		public void BuildEditorScript_KeepsModuleSettings()
		{
			Assert.Equal("ALTER PROCEDURE [dbo].[p] AS SELECT 1\r\nSELECT 2", SqlScript.BuildEditorScript("CREATE PROCEDURE p AS SELECT 1\nSELECT 2", new SqlObjectName("dbo", "p")));

			// ANSI_NULLS/QUOTED_IDENTIFIER를 끈 채 만든 개체는 그 설정을 앞에 붙여야 저장해도 = NULL 비교나 "문자열"의 뜻이 바뀌지 않는다.
			var script = SqlScript.BuildEditorScript("CREATE PROCEDURE dbo.p AS SELECT \"text\" WHERE NULL = NULL", new SqlObjectName("dbo", "p"), usesAnsiNulls: false, usesQuotedIdentifier: false);
			Assert.Equal("SET ANSI_NULLS OFF\r\nGO\r\nSET QUOTED_IDENTIFIER OFF\r\nGO\r\nALTER PROCEDURE dbo.p AS SELECT \"text\" WHERE NULL = NULL", script);
			Assert.Null(SqlScript.ValidateObjectSaveScript(script, "PROCEDURE", new SqlObjectName("dbo", "p")));
		}

		[Theory]
		[InlineData("ALTER PROCEDURE dbo.usp_a AS SELECT 1")]
		[InlineData("alter proc [usp_a] as select 1\r\nGO\r\nEXEC sp_addextendedproperty 'x', 'y', 'SCHEMA', 'dbo', 'PROCEDURE', 'usp_a'")]
		[InlineData("SET ANSI_NULLS ON\r\nGO\r\nCREATE OR ALTER PROCEDURE USP_A AS SELECT 1")]
		public void ValidateObjectSaveScript_AcceptsThisObject(string script)
		{
			Assert.Null(SqlScript.ValidateObjectSaveScript(script, "PROCEDURE", new SqlObjectName("dbo", "usp_a")));
		}

		[Theory]
		// 머리가 다른 개체를 가리키면 저장이 그 개체를 바꾸거나 새로 만든다.
		[InlineData("ALTER PROCEDURE dbo.usp_b AS SELECT 1", "usp_b")]
		[InlineData("ALTER PROCEDURE sales.usp_a AS SELECT 1", "sales.usp_a")]
		[InlineData("ALTER FUNCTION dbo.usp_a() RETURNS INT AS BEGIN RETURN 1 END", "FUNCTION")]
		[InlineData("ALTER PROCEDURE usp_a AS SELECT 1\nGO\nCREATE PROCEDURE usp_c AS SELECT 2", "usp_c")]
		// 정의가 없으면(스크립트만 남은 경우) 실행하지 않는다.
		[InlineData("DELETE FROM orders", "찾지 못했습니다")]
		[InlineData("-- ALTER PROCEDURE usp_a AS SELECT 1", "찾지 못했습니다")]
		public void ValidateObjectSaveScript_RejectsOtherObjectsAndScripts(string script, string expectedInMessage)
		{
			var problem = SqlScript.ValidateObjectSaveScript(script, "PROCEDURE", new SqlObjectName("dbo", "usp_a"));

			Assert.NotNull(problem);
			Assert.Contains(expectedInMessage, problem);
		}

		[Fact]
		public void PrepareObjectSaveScript_RunsOnlyTheDefinitionBatches()
		{
			// 예전에는 저장하는 순간 GO 뒤에 적어 둔 테스트용 EXEC나 DROP까지 실행됐다.
			var script = string.Join("\r\nGO\r\n",
				"SET ANSI_NULLS ON",
				"SET QUOTED_IDENTIFIER OFF;",
				"DROP PROCEDURE dbo.usp_a",
				"ALTER PROCEDURE dbo.usp_a AS SELECT 1",
				"EXEC sys.sp_addextendedproperty 'MS_Description', N'설명', 'SCHEMA', 'dbo', 'PROCEDURE', 'usp_a'",
				"EXEC dbo.usp_purge @days = 0",
				"EXEC sp_updateextendedproperty 'x', 'y'; DELETE FROM orders",
				"SET NOCOUNT ON");

			var prepared = SqlScript.PrepareObjectSaveScript(script, "PROCEDURE", new SqlObjectName("dbo", "usp_a"));

			Assert.Null(prepared.Problem);
			Assert.Equal([3, 6, 7, 8], prepared.SkippedBatches);
			Assert.Equal(4, prepared.Batches.Count);
			Assert.StartsWith("ALTER PROCEDURE dbo.usp_a", prepared.Batches[2]);
			Assert.Contains("sp_addextendedproperty", prepared.Batches[3]);
		}

		[Fact]
		public void PrepareObjectSaveScript_QualifiesHeadersWithoutSchema()
		{
			// 스키마 없는 ALTER는 서버가 접속 사용자의 기본 스키마부터 찾는다. 이 탭의 스키마를 붙여 다른 개체를 바꾸지 않게 한다.
			var prepared = SqlScript.PrepareObjectSaveScript("ALTER PROCEDURE usp_a AS SELECT 1", "PROCEDURE", new SqlObjectName("dbo", "usp_a"));

			Assert.Equal(["ALTER PROCEDURE [dbo].[usp_a] AS SELECT 1"], prepared.Batches);
			Assert.Empty(prepared.SkippedBatches);
		}
		#endregion
	}
}
