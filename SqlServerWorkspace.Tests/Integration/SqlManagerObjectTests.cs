using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;

namespace SqlServerWorkspace.Tests.Integration
{
	/// <summary>
	/// 개체 목록/정의/복제/이름변경/삭제. 실제 SQL Server에서 확인한다.
	/// </summary>
	public class SqlManagerObjectTests
	{
		private const string SchemaScript = """
			CREATE SCHEMA sales
			GO
			CREATE TABLE dbo.orders (id INT PRIMARY KEY)
			GO
			CREATE TABLE sales.orders (id INT PRIMARY KEY, amount INT)
			GO
			CREATE TABLE dbo.[order detail] (id INT PRIMARY KEY)
			GO
			CREATE TABLE dbo.[a.b] (id INT PRIMARY KEY)
			GO
			CREATE VIEW dbo.v_b AS SELECT 1 AS a
			GO
			CREATE VIEW dbo.v_a AS SELECT 1 AS a
			GO
			CREATE VIEW sales.v_sales AS SELECT 1 AS a
			GO
			CREATE FUNCTION dbo.fn_scalar(@a INT) RETURNS INT AS BEGIN RETURN @a END
			GO
			CREATE FUNCTION dbo.fn_inline() RETURNS TABLE AS RETURN SELECT 1 AS a
			GO
			CREATE FUNCTION dbo.fn_multi() RETURNS @t TABLE (a INT) AS BEGIN INSERT @t VALUES (1) RETURN END
			GO
			CREATE PROCEDURE dbo.usp_a AS SELECT 1
			GO
			CREATE PROCEDURE sales.usp_report AS SELECT 2
			GO
			""";

		[SqlFact]
		public void ObjectNames_IncludeSchemasDboFirstAndSorted()
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();

			// 점이 들어간 이름은 [a.b]로 감싸 표시해야 schema.name과 구분된다.
			Assert.Equal(["[a.b]", "order detail", "orders", "sales.orders"], manager.SelectTableNames());
			Assert.Equal(["v_a", "v_b", "sales.v_sales"], manager.SelectViewNames());
			Assert.Equal(["fn_inline", "fn_multi", "fn_scalar"], manager.SelectFunctionNames());
			Assert.Equal(["usp_a", "sales.usp_report"], manager.SelectProcedureNames());

			// 캐시는 한 번의 조회로 네 종류를 같이 읽는다. 종류별 조회와 결과가 같아야 한다.
			var all = manager.SelectAllObjectNames();
			Assert.Equal(manager.SelectTableNames(), all.Tables);
			Assert.Equal(manager.SelectViewNames(), all.Views);
			Assert.Equal(manager.SelectFunctionNames(), all.Functions);
			Assert.Equal(manager.SelectProcedureNames(), all.Procedures);
		}

		[SqlFact]
		public void ObjectNames_SkipTriggersConstraintsTypesAndSynonyms()
		{
			using var db = new TempDatabase("""
				CREATE TABLE dbo.t (id INT CONSTRAINT pk_t PRIMARY KEY, v INT CONSTRAINT df_t_v DEFAULT 0 CONSTRAINT ck_t_v CHECK (v >= 0))
				GO
				CREATE TRIGGER dbo.tr_t ON dbo.t AFTER INSERT AS SET NOCOUNT ON
				GO
				CREATE TYPE dbo.tt AS TABLE (id INT)
				GO
				CREATE SEQUENCE dbo.seq
				GO
				CREATE SYNONYM dbo.syn FOR dbo.t
				""");

			var all = db.Manager().SelectAllObjectNames();

			Assert.Equal(["t"], all.Tables);
			Assert.Empty(all.Views);
			Assert.Empty(all.Functions);
			Assert.Empty(all.Procedures);
		}

		[SqlFact]
		public void SelectDatabaseNames_ContainsTempDatabase()
		{
			using var db = new TempDatabase();

			Assert.Contains(db.Name, TestSql.CreateManager().SelectDatabaseNames());
		}

		[SqlFact]
		public void GetObject_ResolvesDisplayNamesIncludingNonDbo()
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();

			Assert.Contains("SELECT 1", manager.GetObject("usp_a"));
			// 예전에는 OBJECT_ID('usp_report')로 찾아 dbo가 아닌 개체는 빈 에디터가 열렸다.
			Assert.Contains("SELECT 2", manager.GetObject("sales.usp_report"));
			Assert.Equal(string.Empty, manager.GetObject("does_not_exist"));
		}

		[SqlTheory]
		[InlineData("CREATE PROCEDURE dbo.usp_src AS SELECT 'src'")]
		[InlineData("create proc usp_src as select 'src'")]
		[InlineData("CREATE PROCEDURE [dbo].[USP_SRC] AS SELECT 'src'")]
		[InlineData("-- 머리 주석\r\n/* 블록 */\r\nCREATE PROCEDURE usp_src\r\nAS\r\nSELECT 'src'")]
		public void CopyObject_Procedure_WorksForAnyHeaderStyle(string definition)
		{
			// 예전에는 머리가 정확히 'CREATE PROCEDURE [dbo].[원본]'이 아니면 원본을 그대로 다시 만들려다 실패했다.
			using var db = new TempDatabase(definition);
			var manager = db.Manager();

			var result = manager.CopyObject(TreeNodeType.ProcedureNode, "usp_src", "usp_copy");

			Assert.Equal(string.Empty, result);
			Assert.Equal("src", db.Rows("EXEC dbo.usp_copy")[0][0]);
			Assert.Contains("usp_copy", manager.GetObject("usp_copy"), StringComparison.OrdinalIgnoreCase);
		}

		[SqlFact]
		public void CopyObject_OfRenamedProcedure_UsesCurrentName()
		{
			// sp_rename으로 바꾼 프로시저는 정의문에 옛 이름이 남는다. 예전에는 복제가 '옛 이름' 개체를 조용히 다시 만들었다.
			using var db = new TempDatabase("CREATE PROCEDURE [dbo].[usp_old] AS SELECT 1\nGO\nEXEC sp_rename 'usp_old', 'usp_new'");
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.CopyObject(TreeNodeType.ProcedureNode, "usp_new", "usp_new_copy"));

			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.usp_new_copy')"));
			Assert.Null(db.Scalar("SELECT OBJECT_ID('dbo.usp_old')"));
		}

		[SqlFact]
		public void CopyObject_KeepsBodyIntact()
		{
			using var db = new TempDatabase("CREATE PROCEDURE dbo.gen AS SELECT N'ALTER PROCEDURE x' AS a, N'CREATE PROCEDURE [dbo].[gen]' AS b");
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.CopyObject(TreeNodeType.ProcedureNode, "gen", "gen2"));

			var row = db.Rows("EXEC dbo.gen2")[0];
			Assert.Equal("ALTER PROCEDURE x", row[0]);
			Assert.Equal("CREATE PROCEDURE [dbo].[gen]", row[1]);
		}

		[SqlTheory]
		[InlineData(TreeNodeType.FunctionNode, "fn_scalar")]
		[InlineData(TreeNodeType.FunctionNode, "fn_inline")]
		[InlineData(TreeNodeType.FunctionNode, "fn_multi")]
		[InlineData(TreeNodeType.ViewNode, "v_a")]
		[InlineData(TreeNodeType.ProcedureNode, "sales.usp_report")]
		public void CopyObject_AllProgrammableKinds(TreeNodeType type, string source)
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();
			var sourceName = SqlObjectName.FromDisplayName(source);

			Assert.Equal(string.Empty, manager.CopyObject(type, source, "copied"));

			// 새 이름에 스키마를 안 쓰면 원본 스키마를 따른다.
			Assert.NotNull(db.Scalar($"SELECT OBJECT_ID('{sourceName.Schema}.copied')"));
		}

		[SqlFact]
		public void CopyObject_ToOtherSchema_AndErrors()
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.CopyObject(TreeNodeType.ProcedureNode, "usp_a", "sales.usp_a2"));
			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('sales.usp_a2')"));

			Assert.NotEqual(string.Empty, manager.CopyObject(TreeNodeType.ProcedureNode, "usp_a", "usp_a"));
			Assert.Contains("정의를 읽지 못했습니다", manager.CopyObject(TreeNodeType.ProcedureNode, "missing", "x"));
		}

		[SqlTheory]
		[InlineData(TreeNodeType.ProcedureNode, "usp_a", "PROCEDURE")]
		[InlineData(TreeNodeType.FunctionNode, "fn_inline", "FUNCTION")]
		[InlineData(TreeNodeType.ViewNode, "v_a", "VIEW")]
		public void RenameObject_ProgrammableObjectsHaveFreshDefinitions(TreeNodeType type, string source, string keyword)
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.RenameObject(type, source, "renamed"));

			Assert.Null(db.Scalar($"SELECT OBJECT_ID('dbo.{source}')"));
			// sp_rename과 달리 정의문 머리에도 새 이름이 들어 있어야 열어서 저장(ALTER)할 수 있다.
			var definition = manager.GetObject("renamed");
			var header = SqlScript.FindObjectHeader(definition)!;
			Assert.Equal(keyword, header.ObjectKind);
			Assert.Equal("renamed", header.Name.Name);
			Assert.Equal(string.Empty, manager.ExecuteScript(SqlScript.ToAlterStatement(definition)));
		}

		[SqlFact]
		public void RenameObject_KeepsPermissionsPropertiesIndexesAndTriggers()
		{
			// 예전(새로 만들고 원본 삭제)에는 권한, 확장 속성, 인덱스된 뷰의 인덱스, INSTEAD OF 트리거가 모두 사라졌다.
			using var db = new TempDatabase("""
				CREATE TABLE dbo.orders (id INT PRIMARY KEY, amount INT NOT NULL)
				GO
				CREATE PROCEDURE dbo.usp_a AS SELECT 1
				GO
				CREATE USER app_user WITHOUT LOGIN
				GO
				GRANT EXECUTE ON dbo.usp_a TO app_user
				GO
				EXEC sp_addextendedproperty 'MS_Description', N'설명', 'SCHEMA', 'dbo', 'PROCEDURE', 'usp_a'
				GO
				CREATE VIEW dbo.v_indexed WITH SCHEMABINDING AS SELECT id, amount FROM dbo.orders
				GO
				CREATE UNIQUE CLUSTERED INDEX ix_v_indexed ON dbo.v_indexed (id)
				GO
				CREATE VIEW dbo.v_trigger AS SELECT id, amount FROM dbo.orders
				GO
				CREATE TRIGGER dbo.tr_v_trigger ON dbo.v_trigger INSTEAD OF INSERT AS BEGIN SET NOCOUNT ON END
				""");
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ProcedureNode, "usp_a", "usp_b"));
			Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM sys.database_permissions WHERE major_id = OBJECT_ID('dbo.usp_b') AND grantee_principal_id = USER_ID('app_user')"));
			Assert.Equal("설명", db.Scalar("SELECT CONVERT(NVARCHAR(100), value) FROM sys.extended_properties WHERE major_id = OBJECT_ID('dbo.usp_b')"));
			Assert.Equal("usp_b", SqlScript.FindObjectHeader(manager.GetObject("usp_b"))!.Name.Name);

			// 인덱스된 뷰는 ALTER VIEW가 인덱스를 지우므로 머리를 고치지 않는다. 인덱스가 남는다.
			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ViewNode, "v_indexed", "v_indexed2"));
			Assert.Equal("ix_v_indexed", db.Scalar("SELECT name FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.v_indexed2') AND index_id = 1"));

			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ViewNode, "v_trigger", "v_trigger2"));
			Assert.Equal("tr_v_trigger", db.Scalar("SELECT name FROM sys.triggers WHERE parent_id = OBJECT_ID('dbo.v_trigger2')"));
			Assert.Equal("v_trigger2", SqlScript.FindObjectHeader(manager.GetObject("v_trigger2"))!.Name.Name);
		}

		[SqlFact]
		public void RenameObject_EncryptedOrStaleDefinitions()
		{
			// 정의를 읽을 수 없는 개체도 이름은 바꿀 수 있다(예전에는 "정의를 읽지 못했습니다"로 실패했다).
			using var db = new TempDatabase("""
				CREATE PROCEDURE dbo.usp_secret WITH ENCRYPTION AS SELECT 'secret'
				GO
				CREATE TABLE dbo.t (id INT, old_col INT)
				GO
				CREATE PROCEDURE dbo.usp_stale AS SELECT old_col FROM dbo.t
				GO
				ALTER TABLE dbo.t DROP COLUMN old_col
				""");
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ProcedureNode, "usp_secret", "usp_secret2"));
			Assert.Equal("secret", db.Scalar("EXEC dbo.usp_secret2"));

			// 지운 컬럼을 참조해 다시 컴파일되지 않는 프로시저도 이름은 바뀐다(머리 고치기만 건너뛴다).
			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ProcedureNode, "usp_stale", "usp_stale2"));
			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.usp_stale2')"));
			Assert.Null(db.Scalar("SELECT OBJECT_ID('dbo.usp_stale')"));
		}

		[SqlFact]
		public void RenameObject_WhenHeaderFailureAbortsTheTransaction_StillRenames()
		{
			// XACT_ABORT가 켜져 있으면 머리 ALTER의 오류가 트랜잭션 전체를 끝낸다. 예전에는 이름 변경까지 되돌려지고 알 수 없는 오류가 났다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT, old_col INT)\nGO\nCREATE PROCEDURE dbo.usp_stale AS SELECT old_col FROM dbo.t\nGO\nALTER TABLE dbo.t DROP COLUMN old_col");
			var manager = db.Manager();

			TestSql.ExecuteScript("master", "EXEC sp_configure 'user options', 16384; RECONFIGURE;");
			Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
			try
			{
				Assert.Equal(1, manager.Scalar("SELECT CASE WHEN @@OPTIONS & 16384 > 0 THEN 1 ELSE 0 END"));

				Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ProcedureNode, "usp_stale", "usp_stale2"));
				Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.usp_stale2')"));
				Assert.Null(db.Scalar("SELECT OBJECT_ID('dbo.usp_stale')"));
			}
			finally
			{
				TestSql.ExecuteScript("master", "EXEC sp_configure 'user options', 0; RECONFIGURE;");
				Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
			}
		}

		[SqlFact]
		public void RenameAndCopy_KeepQuotedIdentifierAndAnsiNullsSettings()
		{
			// QUOTED_IDENTIFIER OFF로 만든 프로시저의 "문자열"은 SqlClient 기본값(ON)으로 다시 만들면 컬럼 이름이 되어 실패한다.
			using var db = new TempDatabase("SET QUOTED_IDENTIFIER OFF\nGO\nSET ANSI_NULLS OFF\nGO\nCREATE PROCEDURE dbo.usp_legacy AS SELECT \"legacy\" AS v, CASE WHEN NULL = NULL THEN 1 ELSE 0 END AS n");
			var manager = db.Manager();

			var module = manager.GetModuleDefinition(new SqlObjectName("dbo", "usp_legacy"))!;
			Assert.False(module.UsesQuotedIdentifier);
			Assert.False(module.UsesAnsiNulls);

			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.ProcedureNode, "usp_legacy", "usp_legacy2"));
			Assert.Equal(string.Empty, manager.CopyObject(TreeNodeType.ProcedureNode, "usp_legacy2", "usp_legacy3"));

			foreach (var name in new[] { "usp_legacy2", "usp_legacy3" })
			{
				var row = db.Rows($"EXEC dbo.{name}")[0];
				Assert.Equal("legacy", row[0]);
				Assert.Equal(1, row[1]);
				Assert.Equal(0, db.Scalar($"SELECT CAST(uses_quoted_identifier AS INT) + CAST(uses_ansi_nulls AS INT) FROM sys.sql_modules WHERE object_id = OBJECT_ID('dbo.{name}')"));
			}

			Assert.Null(manager.GetModuleDefinition(new SqlObjectName("dbo", "missing")));
		}

		[SqlFact]
		public void RenameObject_FailureLeavesSourceIntact()
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();

			// 대상 이름이 이미 있으면 만들기가 실패하고 트랜잭션이 되돌려져 원본은 그대로다.
			Assert.NotEqual(string.Empty, manager.RenameObject(TreeNodeType.ViewNode, "v_a", "v_b"));

			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.v_a')"));
			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.v_b')"));
		}

		[SqlFact]
		public void RenameObject_TableAndSchemaRules()
		{
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.RenameObject(TreeNodeType.TableNode, "order detail", "order line"));
			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('dbo.[order line]')"));

			Assert.Equal(string.Empty, manager.Rename("sales.orders", "orders2"));
			Assert.NotNull(db.Scalar("SELECT OBJECT_ID('sales.orders2')"));

			Assert.Contains("스키마", manager.RenameObject(TreeNodeType.ProcedureNode, "usp_a", "sales.usp_a"));
		}

		[SqlTheory]
		[InlineData(TreeNodeType.FunctionNode, "fn_scalar")]
		[InlineData(TreeNodeType.FunctionNode, "fn_inline")]
		[InlineData(TreeNodeType.FunctionNode, "fn_multi")]
		[InlineData(TreeNodeType.ViewNode, "sales.v_sales")]
		[InlineData(TreeNodeType.ProcedureNode, "sales.usp_report")]
		public void RemoveObject_ActuallyDrops(TreeNodeType type, string name)
		{
			// 예전에는 테이블 반환 함수나 dbo가 아닌 개체를 지우지 않으면서 성공으로 보고했다.
			using var db = new TempDatabase(SchemaScript);
			var manager = db.Manager();
			var objectName = SqlObjectName.FromDisplayName(name);

			Assert.Equal(string.Empty, manager.RemoveObject(type, name));
			Assert.Null(db.Scalar($"SELECT OBJECT_ID('{objectName.Schema}.{objectName.Name}')"));

			// 없는 개체를 지우면 오류를 돌려준다(조용히 성공하지 않는다).
			Assert.NotEqual(string.Empty, manager.RemoveObject(type, name));
		}

		[SqlFact]
		public void NamesWithQuotes_DoNotBreakQueries()
		{
			using var db = new TempDatabase("CREATE PROCEDURE dbo.[it's] AS SELECT 'q'\nGO\nCREATE TABLE dbo.[o'neil] (id INT PRIMARY KEY, [na'me] INT)");
			var manager = db.Manager();

			Assert.Contains("it's", manager.SelectProcedureNames());
			Assert.Contains("SELECT 'q'", manager.GetObject("it's"));
			Assert.Equal(string.Empty, manager.CopyObject(TreeNodeType.ProcedureNode, "it's", "it''s copy"));
			Assert.Equal(["id", "na'me"], manager.GetTableInfo("o'neil").Columns.Select(x => x.Name));
			Assert.Equal(string.Empty, manager.SetDescription("o'neil", "na'me", "O'Reilly \"quoted\""));
			Assert.Equal("O'Reilly \"quoted\"", manager.GetTableInfo("o'neil").FindColumn("na'me")!.Description);
		}
	}
}
