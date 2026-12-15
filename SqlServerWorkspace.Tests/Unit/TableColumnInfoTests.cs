using SqlServerWorkspace.Data;

using System.Data;

namespace SqlServerWorkspace.Tests.Unit
{
	public class TableColumnInfoTests
	{
		[Theory]
		[InlineData("int", SqlDbType.Int)]
		[InlineData("INT", SqlDbType.Int)]
		[InlineData("numeric", SqlDbType.Decimal)]
		[InlineData("decimal", SqlDbType.Decimal)]
		[InlineData("nvarchar", SqlDbType.NVarChar)]
		[InlineData("datetime2", SqlDbType.DateTime2)]
		[InlineData("datetimeoffset", SqlDbType.DateTimeOffset)]
		[InlineData("uniqueidentifier", SqlDbType.UniqueIdentifier)]
		[InlineData("timestamp", SqlDbType.Timestamp)]
		[InlineData("rowversion", SqlDbType.Timestamp)]
		[InlineData("sql_variant", SqlDbType.Variant)]
		[InlineData("sysname", SqlDbType.NVarChar)]
		[InlineData("geography", SqlDbType.Udt)]
		[InlineData("geometry", SqlDbType.Udt)]
		[InlineData("hierarchyid", SqlDbType.Udt)]
		[InlineData("some_unknown_type", SqlDbType.Udt)]
		[InlineData("5", SqlDbType.Udt)]
		[InlineData("", SqlDbType.Variant)]
		public void MapType_NeverThrows(string type, SqlDbType expected)
		{
			// 예전에는 Enum.Parse가 geography/sql_variant 등에서 예외를 던져 테이블을 열 수 없었다.
			Assert.Equal(expected, TableColumnInfo.MapType(type));
		}

		[Theory]
		[InlineData("int", "10,0", "int")]
		[InlineData("bigint", "19,0", "bigint")]
		[InlineData("smallint", "5,0", "smallint")]
		[InlineData("tinyint", "3,0", "tinyint")]
		[InlineData("money", "19,4", "money")]
		[InlineData("smallmoney", "10,4", "smallmoney")]
		[InlineData("float", "", "float")]
		[InlineData("real", "", "real")]
		[InlineData("bit", "", "bit")]
		[InlineData("decimal", "10,2", "decimal(10,2)")]
		[InlineData("numeric", "18,0", "numeric(18,0)")]
		[InlineData("varchar", "50", "varchar(50)")]
		[InlineData("nvarchar", "-1", "nvarchar(max)")]
		[InlineData("varbinary", "-1", "varbinary(max)")]
		[InlineData("char", "10", "char(10)")]
		[InlineData("text", "2147483647", "text")]
		[InlineData("xml", "-1", "xml")]
		[InlineData("geography", "-1", "geography")]
		public void ToTypeString_ProducesValidDdl(string type, string length, string expected)
		{
			Assert.Equal(expected, new TableColumnInfo("c", type, length, false).ToTypeString());
		}

		[Theory]
		[InlineData("datetime2", 7, "datetime2")]
		[InlineData("datetime2", 3, "datetime2(3)")]
		[InlineData("time", 0, "time(0)")]
		[InlineData("datetimeoffset", 7, "datetimeoffset")]
		[InlineData("datetime", 3, "datetime")]
		public void ToTypeString_DateTimePrecision(string type, int precision, string expected)
		{
			Assert.Equal(expected, new TableColumnInfo("c", type, string.Empty, false) { DateTimePrecision = precision }.ToTypeString());
		}

		[Fact]
		public void IsWritable_ExcludesServerManagedColumns()
		{
			Assert.True(new TableColumnInfo("a", "int", "", false).IsWritable);
			Assert.False(new TableColumnInfo("a", "int", "", false) { IsIdentity = true }.IsWritable);
			Assert.False(new TableColumnInfo("a", "int", "", false) { IsComputed = true }.IsWritable);
			Assert.False(new TableColumnInfo("a", "timestamp", "", false).IsWritable);
			Assert.False(new TableColumnInfo("a", "geography", "", false).IsWritable);
		}

		[Fact]
		public void TableInfo_FindColumn_IsCaseInsensitive()
		{
			var info = new TableInfo("t", "db", "dbo", [new TableColumnInfo("Id", "int", "", true) { IsKey = true }]);

			Assert.NotNull(info.FindColumn("ID"));
			Assert.Null(info.FindColumn("nope"));
			Assert.Throws<KeyNotFoundException>(() => info.GetColumn("nope"));
			Assert.True(info.Exists);
			Assert.Single(info.KeyColumns);
			Assert.Equal("[dbo].[t]", info.ObjectName.Quoted);
		}
	}
}
