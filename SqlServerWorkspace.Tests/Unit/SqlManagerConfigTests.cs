using Microsoft.Data.SqlClient;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.Enums;

using System.Text.Json;

namespace SqlServerWorkspace.Tests.Unit
{
	public class SqlManagerConfigTests
	{
		[Fact]
		public void SqlAuthentication_ConnectionString_SurvivesSpecialCharactersInPassword()
		{
			// 예전에는 문자열을 이어 붙여 ';'나 '='가 들어간 비밀번호로는 접속 문자열이 깨졌다.
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "localhost,1433")
			{
				User = "sa",
				Password = "p;a=s's\"w{o}rd",
				CurrentDatabase = "my db"
			};

			var builder = new SqlConnectionStringBuilder(manager.GetConnectionString());

			Assert.Equal("localhost,1433", builder.DataSource);
			Assert.Equal("sa", builder.UserID);
			Assert.Equal("p;a=s's\"w{o}rd", builder.Password);
			Assert.Equal("my db", builder.InitialCatalog);
			Assert.False(builder.IntegratedSecurity);
			Assert.True(builder.TrustServerCertificate);
			Assert.Equal(0, builder.MinPoolSize);
			Assert.Equal(SqlManager.ApplicationName, builder.ApplicationName);
		}

		[Fact]
		public void WindowsAuthentication_ConnectionString()
		{
			var manager = new SqlManager(AuthenticationType.WindowsAuthentication, @"localhost\SQLEXPRESS") { CurrentDatabase = "db" };

			var builder = new SqlConnectionStringBuilder(manager.GetConnectionString());

			Assert.True(builder.IntegratedSecurity);
			Assert.Equal(@"localhost\SQLEXPRESS", builder.DataSource);
			Assert.Equal("db", builder.InitialCatalog);
			Assert.Equal(SqlConnectionEncryptOption.Optional, builder.Encrypt);
		}

		[Fact]
		public void EmptyCurrentDatabase_ConnectsWithoutInitialCatalog()
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "s") { User = "u", Database = "configured" };

			// 설정(Database)은 접속 DB가 아니다. 예전에는 "db1,db2" 같은 설정 값이 그대로 Initial Catalog로 들어갔다.
			Assert.Equal(string.Empty, new SqlConnectionStringBuilder(manager.GetConnectionString()).InitialCatalog);
		}

		[Fact]
		public void ForDatabase_ReturnsIndependentCopy()
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "s")
			{
				Id = "s_ab12",
				User = "u",
				Password = "p",
				Database = "db1,db2"
			};

			var copy = manager.ForDatabase("db2");
			copy.CurrentDatabase = "changed";

			Assert.NotSame(manager, copy);
			Assert.Equal("s_ab12", copy.Id);
			Assert.Equal("db1,db2", copy.Database);
			Assert.Equal(string.Empty, manager.CurrentDatabase);
			Assert.Equal("db2", manager.ForDatabase("db2").CurrentDatabase);
		}

		[Theory]
		[InlineData("", new string[0])]
		[InlineData("db1", new[] { "db1" })]
		[InlineData(" db1 , db2,,DB1 ", new[] { "db1", "db2" })]
		public void GetConfiguredDatabases(string database, string[] expected)
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "s") { Database = database };

			Assert.Equal(expected, manager.GetConfiguredDatabases());
		}

		[Fact]
		public void DisplayName()
		{
			Assert.Equal("srv (sa)", new SqlManager(AuthenticationType.SqlServerAuthentication, "srv") { User = "sa" }.DisplayName);
			Assert.Equal("srv", new SqlManager(AuthenticationType.WindowsAuthentication, "srv").DisplayName);
		}

		[Fact]
		public void Json_PersistsConfigurationOnly()
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "s")
			{
				Id = "s_ab12",
				User = "u",
				Password = "p",
				Database = "db1,db2",
				CurrentDatabase = "db1"
			};

			var json = JsonSerializer.Serialize(manager);

			Assert.Contains("\"Database\":\"db1,db2\"", json);
			Assert.DoesNotContain("CurrentDatabase", json);
			Assert.DoesNotContain("\"Id\"", json);
			Assert.DoesNotContain("Nodes", json);
			Assert.DoesNotContain("DisplayName", json);
		}

		[Fact]
		public void Json_ReadsLegacyFileWithId()
		{
			var json = """[{"AuthenticationType":2,"Id":"old_x","Server":"s","User":"u","Password":"p","Database":"db"}]""";

			var managers = JsonSerializer.Deserialize<List<SqlManager>>(json)!;

			Assert.Single(managers);
			Assert.Equal(AuthenticationType.SqlServerAuthentication, managers[0].AuthenticationType);
			Assert.Equal("s", managers[0].Server);
			Assert.Equal("db", managers[0].Database);
			Assert.Equal(string.Empty, managers[0].CurrentDatabase);
		}

		[Theory]
		[InlineData(Enums.TreeNodeType.ViewNode, "VIEW")]
		[InlineData(Enums.TreeNodeType.FunctionNode, "FUNCTION")]
		[InlineData(Enums.TreeNodeType.ProcedureNode, "PROCEDURE")]
		[InlineData(Enums.TreeNodeType.TableNode, "TABLE")]
		[InlineData(Enums.TreeNodeType.DatabaseNode, "")]
		public void GetObjectKeyword(Enums.TreeNodeType type, string keyword)
		{
			Assert.Equal(keyword, SqlManager.GetObjectKeyword(type));
		}

		[Fact]
		public void CopyObject_RejectsUnsupportedTypesWithoutConnecting()
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "unreachable") { User = "u" };

			Assert.Equal("복제를 지원하지 않는 항목입니다.", manager.CopyObject(Enums.TreeNodeType.TableNode, "t", "t2"));
			Assert.Equal("삭제를 지원하지 않는 항목입니다.", manager.RemoveObject(Enums.TreeNodeType.TableNode, "t"));
		}

		[Fact]
		public void GetNewTableQuery_QuotesNamesAndSkipsEmptyPrimaryKey()
		{
			var manager = new SqlManager(AuthenticationType.SqlServerAuthentication, "s");

			var withoutKey = manager.GetNewTableQuery("order", [new TableColumnInfo("select", "int", false, true, "")]);
			Assert.Contains("CREATE TABLE [dbo].[order] (", withoutKey);
			Assert.Contains("[select] int NOT NULL", withoutKey);
			Assert.DoesNotContain("PRIMARY KEY", withoutKey);

			var withKey = manager.GetNewTableQuery("sales.t", [new TableColumnInfo("id", "int", true, true, ""), new TableColumnInfo("v", "varchar(10)", false, false, "")]);
			Assert.Contains("CREATE TABLE [sales].[t] (", withKey);
			Assert.Contains("ADD CONSTRAINT [XPK_t] PRIMARY KEY NONCLUSTERED (", withKey);
			Assert.Contains("[id] ASC", withKey);
			Assert.DoesNotContain("[v] ASC", withKey);
		}
	}
}
