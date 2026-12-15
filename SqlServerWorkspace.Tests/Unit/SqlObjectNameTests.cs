using SqlServerWorkspace.Data;

namespace SqlServerWorkspace.Tests.Unit
{
	public class SqlObjectNameTests
	{
		[Theory]
		[InlineData("usp_x", "", "usp_x")]
		[InlineData("dbo.usp_x", "dbo", "usp_x")]
		[InlineData("[dbo].[usp_x]", "dbo", "usp_x")]
		[InlineData("[sales].[order detail]", "sales", "order detail")]
		[InlineData("[a.b]", "", "a.b")]
		[InlineData("[s.x].[n.y]", "s.x", "n.y")]
		[InlineData("[we]]ird]", "", "we]ird")]
		[InlineData("\"quoted\".\"name\"", "quoted", "name")]
		[InlineData("server.db.schema.name", "schema", "name")]
		[InlineData("db..name", "", "name")]
		[InlineData("  dbo . t  ", "dbo", "t")]
		[InlineData("my table", "", "my table")]
		[InlineData("#temp", "", "#temp")]
		[InlineData("", "", "")]
		public void Parse(string text, string schema, string name)
		{
			var parsed = SqlObjectName.Parse(text);

			Assert.Equal(schema, parsed.Schema);
			Assert.Equal(name, parsed.Name);
		}

		[Theory]
		[InlineData("dbo", "usp_x", "usp_x")]
		[InlineData("DBO", "usp_x", "usp_x")]
		[InlineData("", "usp_x", "usp_x")]
		[InlineData("sales", "usp_x", "sales.usp_x")]
		[InlineData("dbo", "a.b", "[a.b]")]
		[InlineData("s.x", "n", "[s.x].n")]
		[InlineData("dbo", "we]ird", "[we]]ird]")]
		[InlineData("dbo", " padded", "[ padded]")]
		[InlineData("dbo", "my table", "my table")]
		[InlineData("dbo", "한글테이블", "한글테이블")]
		public void DisplayName(string schema, string name, string expected)
		{
			Assert.Equal(expected, new SqlObjectName(schema, name).DisplayName);
		}

		[Theory]
		[InlineData("dbo", "usp_x")]
		[InlineData("sales", "usp_x")]
		[InlineData("dbo", "a.b")]
		[InlineData("s.x", "n.y")]
		[InlineData("dbo", "we]ird")]
		[InlineData("dbo", "[bracketed]")]
		[InlineData("dbo", " padded ")]
		[InlineData("dbo", "my table")]
		public void DisplayName_RoundTripsThroughFromDisplayName(string schema, string name)
		{
			var display = SqlObjectName.Display(schema, name);
			var parsed = SqlObjectName.FromDisplayName(display);

			Assert.Equal(schema, parsed.Schema);
			Assert.Equal(name, parsed.Name);
		}

		[Fact]
		public void FromDisplayName_DefaultsToDbo()
		{
			Assert.Equal(new SqlObjectName("dbo", "t"), SqlObjectName.FromDisplayName("t"));
			Assert.Equal(new SqlObjectName("sales", "t"), SqlObjectName.FromDisplayName("sales.t"));
		}

		[Theory]
		[InlineData("", "t", "[t]")]
		[InlineData("dbo", "t", "[dbo].[t]")]
		[InlineData("dbo", "a]b", "[dbo].[a]]b]")]
		[InlineData("s'q", "n'm", "[s'q].[n'm]")]
		public void Quoted(string schema, string name, string expected)
		{
			Assert.Equal(expected, new SqlObjectName(schema, name).Quoted);
		}
	}
}
