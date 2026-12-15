using SqlServerWorkspace.Data;

namespace SqlServerWorkspace.Tests.Unit
{
	public class TableQueryBuilderTests
	{
		private static readonly TableInfo Info = new("t", "db", "dbo",
		[
			new TableColumnInfo("id", "int", "10,0", true) { IsKey = true },
			new TableColumnInfo("name", "varchar", "50", false),
			new TableColumnInfo("title", "nvarchar", "50", false),
			new TableColumnInfo("price", "decimal", "10,2", false),
			new TableColumnInfo("order", "int", "10,0", false),
		]);

		private static string Condition(string column, string value, string op = "=")
		{
			return TableQueryBuilder.BuildCondition(new WhereCondition { Column = column, Operator = op, Value = value }, Info.FindColumn(column));
		}

		[Fact]
		public void DefaultQuery_LimitsRowsAndQuotesName()
		{
			Assert.Equal("SELECT TOP (1000) * FROM [sales].[order detail]", TableQueryBuilder.BuildDefaultQuery(new SqlObjectName("sales", "order detail")));
		}

		[Fact]
		public void Null_UsesIsNull()
		{
			// = NULL은 항상 거짓이라 예전에는 아무 행도 나오지 않았다.
			Assert.Equal("[name] IS NULL", Condition("name", "null"));
			Assert.Equal("[name] IS NOT NULL", Condition("name", " NULL ", "<>"));
		}

		[Fact]
		public void Strings_AreQuotedAndEscaped()
		{
			Assert.Equal("[name] = 'O''Brien'", Condition("name", "O'Brien"));
			Assert.Equal("[title] = N'한글'", Condition("title", "한글"));
		}

		[Fact]
		public void AlreadyQuotedValue_IsUsedAsIs()
		{
			Assert.Equal("[name] = ''", Condition("name", "''"));
			Assert.Equal("[name] <> 'x'", Condition("name", "'x'", "<>"));
		}

		[Fact]
		public void Numbers_AreNotQuotedForNumericColumns()
		{
			Assert.Equal("[id] = 42", Condition("id", "42"));
			Assert.Equal("[price] = 1.50", Condition("price", " 1.50 "));
			// 숫자가 아니면 문자열로 넘겨 서버가 판단하게 한다(구문 오류 대신 변환 오류가 난다).
			Assert.Equal("[id] = 'abc'", Condition("id", "abc"));
		}

		[Fact]
		public void ReservedWordColumn_IsBracketed()
		{
			Assert.Equal("[order] = 1", Condition("order", "1"));
		}

		[Fact]
		public void UnknownColumn_TreatedAsString()
		{
			Assert.Equal("[missing] = '1'", TableQueryBuilder.BuildCondition(new WhereCondition { Column = "missing", Operator = "=", Value = "1" }, null));
		}

		[Fact]
		public void Build_FirstConditionAlwaysWhere_ThenAndOr()
		{
			var query = TableQueryBuilder.Build(new SqlObjectName("dbo", "t"),
			[
				new WhereCondition { LogicalOperator = "AND", Column = "id", Operator = "=", Value = "1" },
				new WhereCondition { LogicalOperator = "OR", Column = "name", Operator = "<>", Value = "a" },
				new WhereCondition { LogicalOperator = "garbage", Column = "title", Operator = "=", Value = "NULL" },
			],
			[
				new OrderCondition { Column = "order", Direction = "DESC" },
				new OrderCondition { Column = "id", Direction = "weird" },
			], Info);

			var lines = query.Split(Environment.NewLine);
			Assert.Equal("SELECT * FROM [dbo].[t]", lines[0]);
			Assert.Equal("WHERE [id] = 1", lines[1]);
			Assert.Equal("OR [name] <> 'a'", lines[2]);
			Assert.Equal("AND [title] IS NULL", lines[3]);
			Assert.Equal("ORDER BY", lines[4]);
			Assert.Equal("[order] DESC, [id] ASC", lines[5]);
		}

		[Fact]
		public void Build_NoConditions()
		{
			Assert.Equal("SELECT * FROM [dbo].[t]" + Environment.NewLine, TableQueryBuilder.Build(new SqlObjectName("dbo", "t"), [], [], null));
		}
	}
}
