using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

namespace SqlServerWorkspace.Tests.Unit
{
	public class SPReferenceAnalyzerTests
	{
		private static readonly ObjectNames Names = new()
		{
			Tables = ["orders", "users", "order detail", "audit", "sales.orders", "logs"],
			Views = ["v_orders", "v_unused"],
			Functions = ["fn_tax", "fn_unused"],
			Procedures = ["usp_main", "usp_child", "usp_unused"]
		};

		[Fact]
		public void FindsAllObjectKinds()
		{
			var body = """
				CREATE PROCEDURE usp_main AS
				SELECT o.*, dbo.fn_tax(o.price) FROM dbo.orders o JOIN [users] u ON u.id = o.user_id
				SELECT * FROM v_orders
				EXEC dbo.usp_child
				""";

			var references = SPReferenceAnalyzer.Analyze(body, Names, "usp_main");

			Assert.Equal(["orders", "users"], references.Tables);
			Assert.Equal(["v_orders"], references.Views);
			Assert.Equal(["fn_tax"], references.Functions);
			Assert.Equal(["usp_child"], references.Procedures);
			Assert.True(references.HasAnyReferences());
		}

		[Fact]
		public void ExcludesItself()
		{
			var references = SPReferenceAnalyzer.Analyze("CREATE PROCEDURE dbo.usp_main AS EXEC usp_main", Names, "usp_main");

			Assert.Empty(references.Procedures);
		}

		[Fact]
		public void IgnoresCommentedReferences()
		{
			var body = "SELECT 1 -- FROM audit\n/* SELECT * FROM logs /* nested */ users */";

			var references = SPReferenceAnalyzer.Analyze(body, Names, "x");

			Assert.Empty(references.Tables);
		}

		[Fact]
		public void CommentWithApostrophe_DoesNotHideFollowingCode()
		{
			// 예전 정규식 방식은 주석 속 작은따옴표를 문자열 시작으로 읽었다.
			var body = "-- don't touch\nSELECT * FROM audit\n-- isn't it\n";

			Assert.Equal(["audit"], SPReferenceAnalyzer.Analyze(body, Names, "x").Tables);
		}

		[Fact]
		public void DynamicSqlStringsCountAsReferences()
		{
			var body = "DECLARE @sql NVARCHAR(MAX) = N'SELECT * FROM logs'; EXEC (@sql)";

			Assert.Equal(["logs"], SPReferenceAnalyzer.Analyze(body, Names, "x").Tables);
		}

		[Fact]
		public void VariablesAndTempTablesWithSameNameDoNotMatch()
		{
			var body = "DECLARE @orders TABLE (id INT); SELECT * FROM @orders; SELECT * INTO #users FROM @orders";

			Assert.Empty(SPReferenceAnalyzer.Analyze(body, Names, "x").Tables);
		}

		[Fact]
		public void BracketedNameWithSpaces()
		{
			Assert.Equal(["order detail"], SPReferenceAnalyzer.Analyze("SELECT * FROM [dbo].[order detail]", Names, "x").Tables);
		}

		[Fact]
		public void NonDboObjectNeedsSchemaInBody()
		{
			Assert.Equal(["orders", "sales.orders"], SPReferenceAnalyzer.Analyze("SELECT * FROM sales.orders", Names, "x").Tables);
			Assert.Equal(["orders"], SPReferenceAnalyzer.Analyze("SELECT * FROM orders", Names, "x").Tables);
		}

		[Fact]
		public void CaseInsensitive()
		{
			Assert.Equal(["users"], SPReferenceAnalyzer.Analyze("select * from USERS", Names, "x").Tables);
		}

		[Fact]
		public void EmptyOrNullBody()
		{
			Assert.False(SPReferenceAnalyzer.Analyze(string.Empty, Names, "x").HasAnyReferences());
			Assert.False(SPReferenceAnalyzer.Analyze(null!, Names, "x").HasAnyReferences());
		}

		[Fact]
		public void SameNameInOtherSchemaAndKind_MatchesOnlyWithItsSchema()
		{
			var names = new ObjectNames
			{
				Tables = ["dup", "sales.dup"],
				Views = ["hr.dup"],
				Procedures = ["usp_dup", "sales.usp_dup"]
			};

			Assert.Equal(["dup"], SPReferenceAnalyzer.Analyze("SELECT * FROM dup", names, "x").Tables);
			Assert.Empty(SPReferenceAnalyzer.Analyze("SELECT * FROM dup", names, "x").Views);

			var references = SPReferenceAnalyzer.Analyze("SELECT * FROM dup JOIN hr.dup ON 1 = 1; EXEC usp_dup; EXEC sales.usp_dup", names, "sales.usp_dup");

			// 본문에 sales가 있으므로 sales.dup도 참조로 본다(휴리스틱).
			Assert.Equal(["dup", "sales.dup"], references.Tables);
			Assert.Equal(["hr.dup"], references.Views);
			// 자기 자신(sales.usp_dup)만 빠지고 dbo의 같은 이름 프로시저는 참조다.
			Assert.Equal(["usp_dup"], references.Procedures);
		}

		[Fact]
		public void ResultsFollowTheListOrderNotTheBodyOrder()
		{
			var references = SPReferenceAnalyzer.Analyze("SELECT * FROM users; SELECT * FROM logs; SELECT * FROM audit; SELECT * FROM orders", Names, "x");

			Assert.Equal(["orders", "users", "audit", "logs"], references.Tables);
		}

		[Fact]
		public void LargeNameList_FindsReferencesThroughTheIndex()
		{
			// 개체가 수만 개인 DB. 예전에는 분석할 때마다 이름을 전부 하나씩 해석해 비교했다.
			var names = new ObjectNames
			{
				Tables = [.. Enumerable.Range(0, 20000).Select(i => $"TB_{i:00000}")],
				Procedures = [.. Enumerable.Range(0, 40000).Select(i => $"USP_{i:00000}")]
			};

			var references = SPReferenceAnalyzer.Analyze("SELECT * FROM TB_19999 t JOIN tb_00001 ON 1 = 1; EXEC USP_12345", names, "USP_00000");

			Assert.Equal(["TB_00001", "TB_19999"], references.Tables);
			Assert.Equal(["USP_12345"], references.Procedures);
		}

		[Fact]
		public void BuildReferenceNodes_CreatesTypedChildrenUnderProcedurePath()
		{
			var procedure = new TreeNode("usp_main", TreeNodeType.ProcedureNode, TreePath.ForObject("srv_x", "db", TreePath.ProcedureTitle, "usp_main"));
			var references = new SPReferences
			{
				Tables = ["orders"],
				Views = ["v_orders"],
				Functions = ["fn_tax"],
				Procedures = ["usp_child"]
			};

			var nodes = SPReferenceAnalyzer.BuildReferenceNodes(procedure, references);

			Assert.Equal([TreeNodeType.TableNode, TreeNodeType.ViewNode, TreeNodeType.FunctionNode, TreeNodeType.ProcedureNode], nodes.Select(x => x.Type));
			Assert.All(nodes, x => Assert.Equal(procedure.Path, x.ParentPath));
			Assert.All(nodes, x => Assert.Equal("db", x.GetDatabaseName()));
			Assert.All(nodes, x => Assert.False(string.IsNullOrEmpty(x.SvgData)));
		}
	}
}
