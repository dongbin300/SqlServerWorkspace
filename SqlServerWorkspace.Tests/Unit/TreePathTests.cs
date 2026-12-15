using SqlServerWorkspace.DataModels;

namespace SqlServerWorkspace.Tests.Unit
{
	public class TreePathTests
	{
		[Theory]
		[InlineData("plain")]
		[InlineData("a/b")]
		[InlineData("100%")]
		[InlineData("%2F literally")]
		[InlineData("%25%2f/%")]
		[InlineData("한글/이름")]
		[InlineData("")]
		[InlineData("trailing/")]
		public void Escape_Unescape_RoundTrips(string segment)
		{
			var escaped = TreePath.Escape(segment);

			Assert.DoesNotContain('/', escaped);
			Assert.Equal(segment, TreePath.Unescape(escaped));
		}

		[Fact]
		public void Escape_LeavesOrdinaryNamesUntouched()
		{
			Assert.Equal("usp_GetUser", TreePath.Escape("usp_GetUser"));
			Assert.Equal("sales.orders", TreePath.Escape("sales.orders"));
		}

		[Fact]
		public void Unescape_IgnoresUnknownOrIncompleteSequences()
		{
			Assert.Equal("%41", TreePath.Unescape("%41"));
			Assert.Equal("%2", TreePath.Unescape("%2"));
			Assert.Equal("%", TreePath.Unescape("%"));
		}

		[Fact]
		public void ObjectPath_FollowsDocumentedConvention()
		{
			var path = TreePath.ForObject("srv_ab12", "MyDb", TreePath.ProcedureTitle, "usp_x");

			Assert.Equal("srv_ab12/MyDb/Procedure/usp_x", path);
			Assert.Equal("srv_ab12", TreePath.GetConnectionId(path));
			Assert.Equal("MyDb", TreePath.GetDatabaseName(path));
			Assert.Equal("srv_ab12/MyDb/Procedure", TreePath.GetParent(path));
			Assert.Equal("usp_x", TreePath.GetLeafName(path));
		}

		[Fact]
		public void SlashInDatabaseOrObjectName_DoesNotShiftSegments()
		{
			// 예전에는 DB 이름의 '/' 때문에 GetDatabaseName이 엉뚱한 구간을 돌려주고 부모 경로도 틀어졌다.
			var path = TreePath.ForObject("srv/1_ab12", "db/with/slash", TreePath.TableTitle, "a/b");

			Assert.Equal("srv/1_ab12", TreePath.GetConnectionId(path));
			Assert.Equal("db/with/slash", TreePath.GetDatabaseName(path));
			Assert.Equal(TreePath.ForTitle("srv/1_ab12", "db/with/slash", TreePath.TableTitle), TreePath.GetParent(path));
			Assert.Equal("a/b", TreePath.GetLeafName(path));
			Assert.Equal(["srv/1_ab12", "db/with/slash", "Table", "a/b"], TreePath.GetSegments(path));
		}

		[Fact]
		public void ServerPath_HasNoDatabaseAndNoParent()
		{
			var path = TreePath.Root("srv_ab12");

			Assert.Equal(string.Empty, TreePath.GetDatabaseName(path));
			Assert.Equal(string.Empty, TreePath.GetParent(path));
			Assert.Equal("srv_ab12", TreePath.GetConnectionId(path));
		}

		[Fact]
		public void Combine_WithEmptyParent_ReturnsEscapedSegment()
		{
			Assert.Equal("a%2Fb", TreePath.Combine(string.Empty, "a/b"));
			Assert.Equal("x/y/z", TreePath.Combine("x", "y", "z"));
		}

		[Fact]
		public void EmptyDatabaseName_StillKeepsTitleOutOfDatabaseSegment()
		{
			// 예전 CombinePath는 "{id}/" 뒤에 바로 "Table"을 붙여 Table이 DB 이름으로 읽혔다.
			var titlePath = TreePath.ForTitle("srv_ab12", string.Empty, TreePath.TableTitle);

			Assert.Equal(string.Empty, TreePath.GetDatabaseName(titlePath));
			Assert.Equal("Table", TreePath.GetLeafName(titlePath));
		}
	}
}
