using SqlServerWorkspace.Data;
using SqlServerWorkspace.Tests.Infrastructure;

using System.Data;

namespace SqlServerWorkspace.Tests.Integration
{
	/// <summary>
	/// 테이블 메타데이터와 그리드 저장(SaveTableChanges). 데이터를 직접 쓰는 경로라 실제 서버에서 꼼꼼히 확인한다.
	/// </summary>
	public class SqlManagerTableTests
	{
		/// <summary>
		/// 테이블 뷰와 같은 방식으로 읽는다(행은 Unchanged, 컬럼은 NULL 허용).
		/// </summary>
		private static (DataTable Table, TableInfo Info) Load(SqlManager manager, string displayName, string? query = null)
		{
			var table = manager.Select(query ?? TableQueryBuilder.BuildDefaultQuery(SqlObjectName.FromDisplayName(displayName)));
			foreach (DataColumn column in table.Columns)
			{
				column.AllowDBNull = true;
			}
			return (table, manager.GetTableInfo(displayName));
		}

		#region GetTableInfo
		[SqlFact]
		public void GetTableInfo_ColumnsInOrderWithFlags()
		{
			using var db = new TempDatabase("""
				CREATE TABLE dbo.t (
					z INT IDENTITY(1,1) NOT NULL,
					b VARCHAR(20) NOT NULL,
					a DECIMAL(10,2) NULL,
					c AS (a * 2),
					rv ROWVERSION,
					CONSTRAINT PK_t PRIMARY KEY (b, z))
				GO
				EXEC sp_addextendedproperty 'MS_Description', N'설명 b', 'SCHEMA', 'dbo', 'TABLE', 't', 'COLUMN', 'b'
				""");

			var info = db.Manager().GetTableInfo("t");

			Assert.True(info.Exists);
			Assert.Equal("dbo", info.Schema);
			Assert.Equal(db.Name, info.Catalog);
			Assert.Equal(["z", "b", "a", "c", "rv"], info.Columns.Select(x => x.Name));
			Assert.Equal(["b", "z"], info.KeyColumns.Select(x => x.Name).OrderBy(x => x));
			Assert.True(info.GetColumn("z").IsIdentity);
			Assert.True(info.GetColumn("c").IsComputed);
			Assert.True(info.GetColumn("rv").IsRowVersion);
			Assert.True(info.GetColumn("b").IsNotNull);
			Assert.Equal("설명 b", info.GetColumn("b").Description);
			Assert.Equal(["b", "a"], info.Columns.Where(x => x.IsWritable).Select(x => x.Name));
		}

		[SqlFact]
		public void GetTableInfo_DoesNotMixSameNameTablesFromOtherSchemas()
		{
			// 예전에는 TABLE_NAME만으로 찾아 두 스키마의 컬럼이 한 테이블처럼 섞였다(id,x,y).
			using var db = new TempDatabase("CREATE SCHEMA s\nGO\nCREATE TABLE dbo.t (id INT PRIMARY KEY)\nGO\nCREATE TABLE s.t (x INT, y INT)");
			var manager = db.Manager();

			Assert.Equal(["id"], manager.GetTableInfo("t").Columns.Select(x => x.Name));
			Assert.Equal(["x", "y"], manager.GetTableInfo("s.t").Columns.Select(x => x.Name));
			Assert.Equal("s", manager.GetTableInfo("s.t").Schema);
		}

		[SqlFact]
		public void GetTableInfo_ParsedUserNameUsesServerResolution()
		{
			using var db = new TempDatabase("CREATE SCHEMA s\nGO\nCREATE TABLE s.only_here (id INT PRIMARY KEY)");
			var manager = db.Manager();

			var info = manager.GetTableInfo(SqlScript.FindEditableTable("SELECT * FROM [s].[only_here]", out _)!.Name);

			Assert.True(info.Exists);
			Assert.Equal("s", info.Schema);
			Assert.False(manager.GetTableInfo("only_here").Exists);
		}

		[SqlFact]
		public void GetTableInfo_SpecialNamesAndMissingTable()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.[my.table] ([col.1] INT PRIMARY KEY, [order] INT)");
			var manager = db.Manager();

			Assert.Equal(["col.1", "order"], manager.GetTableInfo("[my.table]").Columns.Select(x => x.Name));
			Assert.False(manager.GetTableInfo("nope").Exists);
		}

		[SqlFact]
		public void TypeStrings_RoundTripThroughDdl()
		{
			// 예전에는 smallint(5,0), float(53,), varchar(-1) 같은 형식이 만들어져 Create/Edit가 실패했다.
			const string columns = """
				a SMALLINT, b TINYINT, c FLOAT, d REAL, e MONEY, f VARCHAR(MAX), g NVARCHAR(50), h DECIMAL(10,2),
				i BIT, j DATETIME2(3), k INT, l BIGINT, m NUMERIC(18,4), n CHAR(5), o VARBINARY(MAX), p TIME(0),
				q DATETIMEOFFSET, r UNIQUEIDENTIFIER, s XML, t DATE, u SMALLDATETIME, v NTEXT, w BINARY(8)
				""";
			using var db = new TempDatabase($"CREATE TABLE dbo.src ({columns})");
			var manager = db.Manager();
			var info = manager.GetTableInfo("src");

			var ddl = $"CREATE TABLE dbo.dst ({string.Join(", ", info.Columns.Select(x => $"[{x.Name}] {x.ToTypeString()}"))})";
			Assert.Equal(string.Empty, manager.Execute(ddl));

			var copy = manager.GetTableInfo("dst");
			Assert.Equal(info.Columns.Select(x => x.ToTypeString()), copy.Columns.Select(x => x.ToTypeString()));
			Assert.Equal("varchar(max)", info.GetColumn("f").ToTypeString());
			Assert.Equal("datetime2(3)", info.GetColumn("j").ToTypeString());
		}

		[SqlFact]
		public void GetCreateTableQuery_IsExecutable()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT NOT NULL, v NVARCHAR(MAX) NULL, d DECIMAL(9,3) NOT NULL, CONSTRAINT PK_t PRIMARY KEY (id))");
			var manager = db.Manager();

			var script = manager.GetCreateTableQuery("t").Replace("[dbo].[t]", "[dbo].[t2]").Replace("[XPK_t]", "[XPK_t2]");

			Assert.Equal(string.Empty, manager.ExecuteScript(script));
			var copy = manager.GetTableInfo("t2");
			Assert.Equal(["id"], copy.KeyColumns.Select(x => x.Name));
			Assert.True(copy.GetColumn("d").IsNotNull);
			Assert.False(copy.GetColumn("v").IsNotNull);
		}
		#endregion

		#region SaveTableChanges
		[SqlFact]
		public void Save_InsertUpdateDelete()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v NVARCHAR(20) NULL)\nGO\nINSERT t VALUES (1, N'a'), (2, N'b'), (3, N'c')");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			table.Rows[0]["v"] = "수정";
			table.Rows[1].Delete();
			table.Rows.Add(4, "새 행");

			var result = manager.SaveTableChanges(info, table);

			Assert.True(result.Success, result.Message);
			Assert.Equal((1, 1, 1), (result.Inserted, result.Updated, result.Deleted));
			Assert.Equal([[1, "수정"], [3, "c"], [4, "새 행"]], db.Rows("SELECT id, v FROM t ORDER BY id").Select(x => x.Cast<object>().ToArray()));
		}

		[SqlFact]
		public void Save_UnchangedTable_DoesNothing()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v INT)\nGO\nINSERT t VALUES (1, 1)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			// 같은 값을 다시 넣어도(Modified 상태지만 값이 같으면) UPDATE하지 않는다.
			table.Rows[0]["v"] = 1;

			var result = manager.SaveTableChanges(info, table);

			Assert.True(result.Success);
			Assert.False(result.HasChanges);
		}

		[SqlFact]
		public void Save_IdentityTable_MultipleNewRows_AndSecondLoadDoesNotDuplicate()
		{
			// 예전에는 저장 후 비교 기준을 갱신하지 않아 Save를 다시 누르면 추가한 행이 또 들어갔다(3 → 5행).
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT IDENTITY PRIMARY KEY, v VARCHAR(10) NULL)\nGO\nINSERT t (v) VALUES ('a')");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			var r1 = table.NewRow(); r1["v"] = "b"; table.Rows.Add(r1);
			var r2 = table.NewRow(); r2["v"] = "c"; table.Rows.Add(r2);

			Assert.True(manager.SaveTableChanges(info, table).Success);
			Assert.Equal(3, db.Scalar("SELECT COUNT(*) FROM t"));

			// 화면은 저장 후 다시 조회한다.
			var (reloaded, _) = Load(manager, "t");
			var again = manager.SaveTableChanges(info, reloaded);

			Assert.True(again.Success);
			Assert.False(again.HasChanges);
			Assert.Equal(3, db.Scalar("SELECT COUNT(*) FROM t"));
			Assert.Equal([1, 2, 3], reloaded.Rows.Cast<DataRow>().Select(x => (int)x["id"]));
		}

		[SqlFact]
		public void Save_SkipsComputedRowVersionAndIdentityColumns()
		{
			// 예전에는 계산 컬럼까지 UPDATE하려다 저장이 항상 실패했다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT IDENTITY PRIMARY KEY, a INT NULL, b AS (a * 2), rv ROWVERSION)\nGO\nINSERT t (a) VALUES (1)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			table.Rows[0]["a"] = 5;
			var newRow = table.NewRow();
			newRow["a"] = 7;
			table.Rows.Add(newRow);

			var result = manager.SaveTableChanges(info, table);

			Assert.True(result.Success, result.Message);
			Assert.Equal([[5, 10], [7, 14]], db.Rows("SELECT a, b FROM t ORDER BY id").Select(x => x.Cast<object>().ToArray()));
		}

		[SqlFact]
		public void Save_EditedPrimaryKey_UpdatesTheOriginalRow()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (code VARCHAR(10) PRIMARY KEY, v INT)\nGO\nINSERT t VALUES ('a', 1), ('b', 2)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			table.Rows[0]["code"] = "a2";

			var result = manager.SaveTableChanges(info, table);

			Assert.True(result.Success, result.Message);
			Assert.Equal((0, 1, 0), (result.Inserted, result.Updated, result.Deleted));
			Assert.Equal([["a2", 1], ["b", 2]], db.Rows("SELECT code, v FROM t ORDER BY code").Select(x => x.Cast<object>().ToArray()));
		}

		[SqlFact]
		public void Save_CompositeKey()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (a INT, b INT, v INT, PRIMARY KEY (a, b))\nGO\nINSERT t VALUES (1, 1, 10), (1, 2, 20)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			table.Rows[1]["v"] = 99;
			table.Rows[0].Delete();

			Assert.True(manager.SaveTableChanges(info, table).Success);
			Assert.Equal([[1, 2, 99]], db.Rows("SELECT a, b, v FROM t").Select(x => x.Cast<object>().ToArray()));
		}

		[SqlFact]
		public void Save_NullsDefaultsAndTypes()
		{
			using var db = new TempDatabase("""
				CREATE TABLE dbo.t (
					id INT PRIMARY KEY,
					created DATETIME NOT NULL DEFAULT ('2001-02-03'),
					amount DECIMAL(10,2) NULL,
					data VARBINARY(MAX) NULL,
					name_k VARCHAR(20) COLLATE Korean_Wansung_CI_AS NULL,
					name_n NVARCHAR(20) NULL,
					flag BIT NULL,
					uid UNIQUEIDENTIFIER NULL)
				""");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			var row = table.NewRow();
			row["id"] = 1;
			row["amount"] = 12.34m;
			row["data"] = new byte[] { 1, 2, 3 };
			row["name_k"] = "한글";
			row["name_n"] = "한글N";
			row["flag"] = true;
			row["uid"] = Guid.Parse("11111111-2222-3333-4444-555555555555");
			table.Rows.Add(row);

			var result = manager.SaveTableChanges(info, table);
			Assert.True(result.Success, result.Message);

			var saved = db.Rows("SELECT created, amount, data, name_k, name_n, flag, uid FROM t")[0];
			// 비워 둔 컬럼은 INSERT에서 빼서 DEFAULT가 적용된다.
			Assert.Equal(new DateTime(2001, 2, 3), saved[0]);
			Assert.Equal(12.34m, saved[1]);
			Assert.Equal(new byte[] { 1, 2, 3 }, saved[2]);
			Assert.Equal("한글", saved[3]);
			Assert.Equal("한글N", saved[4]);
			Assert.Equal(true, saved[5]);
			Assert.Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"), saved[6]);

			// 값을 지우면(NULL) UPDATE로 NULL이 들어간다. varbinary NULL도 형식 오류 없이 들어가야 한다.
			var (reloaded, _) = Load(manager, "t");
			reloaded.Rows[0]["data"] = DBNull.Value;
			reloaded.Rows[0]["amount"] = DBNull.Value;
			Assert.True(manager.SaveTableChanges(info, reloaded).Success);
			Assert.Equal([null, null], db.Rows("SELECT data, amount FROM t")[0]);
		}

		[SqlFact]
		public void Save_RowChangedElsewhere_RollsBackEverything()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v INT)\nGO\nINSERT t VALUES (1, 1), (2, 2)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			// 새 행을 맨 앞에 넣어 INSERT가 먼저 실행된 뒤 UPDATE가 실패하게 한다.
			var newRow = table.NewRow();
			newRow["id"] = 3;
			newRow["v"] = 3;
			table.Rows.InsertAt(newRow, 0);
			table.Rows[2]["v"] = 20;
			db.Execute("DELETE FROM t WHERE id = 2");

			var result = manager.SaveTableChanges(info, table);

			Assert.False(result.Success);
			Assert.Contains("id=2", result.Message);
			// 앞서 실행된 INSERT도 되돌려진다.
			Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM t"));
		}

		[SqlFact]
		public void Save_ErrorRollsBackEverything()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v INT NOT NULL)\nGO\nINSERT t VALUES (1, 1)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			table.Rows[0]["v"] = 100;
			table.Rows.Add(1, 5);

			var result = manager.SaveTableChanges(info, table);

			Assert.False(result.Success);
			Assert.Equal(1, db.Scalar("SELECT v FROM t WHERE id = 1"));
		}

		[SqlFact]
		public void Save_RefusesUnsafeShapes()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, v INT)\nGO\nCREATE TABLE dbo.nokey (v INT)\nGO\nINSERT t VALUES (1, 1)");
			var manager = db.Manager();

			var (noKeyTable, noKeyInfo) = Load(manager, "nokey");
			Assert.Contains("기본키가 없는", manager.SaveTableChanges(noKeyInfo, noKeyTable).Message);

			var (withoutKey, info) = Load(manager, "t", "SELECT v FROM t");
			withoutKey.Rows[0]["v"] = 2;
			Assert.Contains("기본키 컬럼", manager.SaveTableChanges(info, withoutKey).Message);

			var (withAlias, _) = Load(manager, "t", "SELECT id, v, v + 1 AS extra FROM t");
			withAlias.Rows[0]["v"] = 2;
			Assert.Contains("extra", manager.SaveTableChanges(info, withAlias).Message);

			Assert.Equal(1, db.Scalar("SELECT v FROM t"));
			Assert.False(manager.SaveTableChanges(new TableInfo("x", "", "dbo", []), withAlias).Success);
		}

		[SqlFact]
		public void Save_UdtColumnsAreReadButNotWritten()
		{
			// 예전에는 geography/hierarchyid 컬럼이 있으면 테이블을 열 수조차 없었다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, g GEOGRAPHY NULL, h HIERARCHYID NULL, v INT)\nGO\nINSERT t VALUES (1, geography::Point(1, 2, 4326), hierarchyid::GetRoot(), 1)");
			var manager = db.Manager();
			var (table, info) = Load(manager, "t");

			Assert.IsType<byte[]>(table.Rows[0]["g"]);
			Assert.False(info.GetColumn("g").IsWritable);

			table.Rows[0]["v"] = 2;
			Assert.True(manager.SaveTableChanges(info, table).Success);
			Assert.Equal(2, db.Scalar("SELECT v FROM t"));
			Assert.NotNull(db.Scalar("SELECT g.STAsText() FROM t"));
		}
		#endregion

		#region Columns / Keys / Descriptions
		[SqlFact]
		public void ColumnOperations_WithSpecialNames()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.[order] ([select] INT NOT NULL PRIMARY KEY)");
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.AddColumn("order", "from", "varchar(10)", "설명 '1'", false));
			Assert.Equal(string.Empty, manager.ModifyColumn("order", "from", "where", "varchar(20)", null, true));
			Assert.Equal(string.Empty, manager.ModifyColumn("order", "where", "where", null, "새 설명", null));

			var column = manager.GetTableInfo("order").GetColumn("where");
			Assert.Equal("varchar(20)", column.ToTypeString());
			Assert.True(column.IsNotNull);
			Assert.Equal("새 설명", column.Description);

			Assert.Equal(string.Empty, manager.DropColumn("order", "where"));
			Assert.Null(manager.GetTableInfo("order").FindColumn("where"));
		}

		[SqlFact]
		public void ModifyColumn_DescriptionOnlyDoesNotAlterKeyColumn()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT NOT NULL CONSTRAINT PK_t PRIMARY KEY, v INT)");
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.ModifyColumn("t", "id", "id", null, "키 설명", null));
			Assert.Equal("키 설명", manager.GetTableInfo("t").GetColumn("id").Description);
		}

		[SqlFact]
		public void SetPrimaryKey_PreservesClusteringAndReportsForeignKeys()
		{
			using var db = new TempDatabase("""
				CREATE TABLE dbo.parent (id INT NOT NULL, code INT NOT NULL, CONSTRAINT PK_parent PRIMARY KEY CLUSTERED (id))
				GO
				CREATE TABLE dbo.child (id INT PRIMARY KEY, parent_id INT CONSTRAINT FK_child_parent REFERENCES dbo.parent (id))
				""");
			var manager = db.Manager();

			Assert.Equal(["[dbo].[child] (FK_child_parent)"], manager.GetReferencingForeignKeys("parent"));

			Assert.Equal(string.Empty, manager.SetPrimaryKey("parent", ["id", "code"]));

			Assert.Equal("CLUSTERED", db.Scalar("SELECT type_desc FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.parent') AND is_primary_key = 1"));
			Assert.Equal(["id", "code"], manager.GetTablePrimaryKeyNames("parent"));
			Assert.Empty(manager.GetReferencingForeignKeys("parent"));
		}

		[SqlFact]
		public void SetPrimaryKey_FailureChangesNothing()
		{
			// 예전에는 외래키/PK를 지운 뒤 새 PK 만들기가 실패하면(NULL 허용 컬럼 등) 키 없는 테이블로 남았다.
			using var db = new TempDatabase("""
				CREATE TABLE dbo.parent (id INT NOT NULL, maybe INT NULL, CONSTRAINT PK_parent PRIMARY KEY CLUSTERED (id))
				GO
				CREATE TABLE dbo.child (id INT PRIMARY KEY, parent_id INT CONSTRAINT FK_child_parent REFERENCES dbo.parent (id))
				""");
			var manager = db.Manager();

			Assert.NotEqual(string.Empty, manager.SetPrimaryKey("parent", ["id", "maybe"]));

			Assert.Equal("PK_parent", db.Scalar("SELECT name FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('dbo.parent') AND type = 'PK'"));
			Assert.Equal(["[dbo].[child] (FK_child_parent)"], manager.GetReferencingForeignKeys("parent"));

			// 컬럼 없이 부르면 PK만 지운다.
			Assert.Equal(string.Empty, manager.SetPrimaryKey("parent", []));
			Assert.Empty(manager.GetTablePrimaryKeyNames("parent"));
		}

		[SqlFact]
		public void SetPrimaryKey_KeepsForeignKeysOnUniqueKeys()
		{
			// 예전에는 이 테이블을 참조하는 외래키를 모두 지워, UNIQUE 키를 참조하던 외래키까지 사라졌다.
			using var db = new TempDatabase("""
				CREATE TABLE dbo.customer (id INT NOT NULL CONSTRAINT PK_customer PRIMARY KEY, code VARCHAR(10) NOT NULL CONSTRAINT UQ_customer_code UNIQUE)
				GO
				CREATE TABLE dbo.orders (id INT PRIMARY KEY, customer_id INT CONSTRAINT FK_orders_customer REFERENCES dbo.customer (id), customer_code VARCHAR(10) CONSTRAINT FK_orders_code REFERENCES dbo.customer (code))
				""");
			var manager = db.Manager();

			Assert.Equal(["[dbo].[orders] (FK_orders_customer)"], manager.GetReferencingForeignKeys("customer"));

			Assert.Equal(string.Empty, manager.SetPrimaryKey("customer", ["id", "code"]));

			Assert.Equal(["FK_orders_code"], db.Rows("SELECT name FROM sys.foreign_keys WHERE parent_object_id = OBJECT_ID('dbo.orders')").Select(x => x[0]));
		}

		[SqlFact]
		public void SaveTableChanges_RefusesGeneratedColumnNames()
		{
			// 이름이 없거나 겹친 결과 컬럼에는 앱이 이름을 지어 붙인다(Column2, id_2). 실제 컬럼 이름이 우연히 같으면 그 컬럼에 저장됐다.
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT PRIMARY KEY, Column2 INT NULL)\nGO\nINSERT t VALUES (1, 10)");
			var manager = db.Manager();
			var info = manager.GetTableInfo("t");

			var data = manager.ExecuteMultipleQueries("SELECT id, 5 FROM t").Tables.Single();
			Assert.Equal(["id", "Column2"], data.Columns.Cast<System.Data.DataColumn>().Select(x => x.ColumnName));
			Assert.True(SqlManager.IsGeneratedColumnName(data.Columns[1]));
			data.Rows[0][1] = 99;

			var result = manager.SaveTableChanges(info, data);

			Assert.False(result.Success);
			Assert.Equal(10, db.Scalar("SELECT Column2 FROM t"));
		}

		[SqlFact]
		public void GetTableInfo_OnlyUserTables()
		{
			// 뷰나 테이블 반환 함수는 그리드 저장 대상이 아니다(예전에는 PK가 있는 함수 반환 테이블도 테이블처럼 읽었다).
			using var db = new TempDatabase("""
				CREATE TABLE dbo.t (id INT PRIMARY KEY)
				GO
				CREATE VIEW dbo.v AS SELECT id FROM dbo.t
				GO
				CREATE FUNCTION dbo.f() RETURNS @r TABLE (id INT PRIMARY KEY) AS BEGIN RETURN END
				""");
			var manager = db.Manager();

			Assert.True(manager.GetTableInfo("t").Exists);
			Assert.False(manager.GetTableInfo("v").Exists);
			Assert.False(manager.GetTableInfo("f").Exists);
		}

		[SqlFact]
		public void MakeTable_WithAndWithoutKeys()
		{
			using var db = new TempDatabase();
			var manager = db.Manager();

			Assert.Equal(string.Empty, manager.MakeTable("no_key", [new TableColumnInfo("v", "int", false, false, "")]));
			Assert.Equal(string.Empty, manager.MakeTable("with key", [new TableColumnInfo("id", "int", true, true, "아이디"), new TableColumnInfo("v", "varchar(10)", false, false, "")]));

			var info = manager.GetTableInfo("with key");
			Assert.Equal(["id"], info.KeyColumns.Select(x => x.Name));
			Assert.Equal("아이디", info.GetColumn("id").Description);
			// 빈 설명은 확장 속성을 만들지 않는다.
			Assert.Equal(1, db.Scalar("SELECT COUNT(*) FROM sys.extended_properties WHERE major_id = OBJECT_ID('dbo.[with key]')"));
		}

		[SqlFact]
		public void GetCopyDataQuery_UsesCommonWritableColumns()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.src (id INT, b INT, a INT, only_src INT)\nGO\nCREATE TABLE dbo.dst (seq INT IDENTITY, a INT, b INT, id INT)\nGO\nINSERT src VALUES (1, 2, 3, 4)");
			var manager = db.Manager();

			var query = manager.GetCopyDataQuery("src", "dst");

			Assert.Equal(string.Empty, manager.Execute(query));
			Assert.Equal([[3, 2, 1]], db.Rows("SELECT a, b, id FROM dst").Select(x => x.Cast<object>().ToArray()));
		}

		[SqlFact]
		public void GetMergeQuery_QuotesNamesAndSkipsServerColumns()
		{
			using var db = new TempDatabase("CREATE TABLE dbo.t (id INT IDENTITY PRIMARY KEY, [order] INT, c AS ([order] + 1))");

			var merge = db.Manager().GetMergeQuery("t");

			Assert.Contains("MERGE [dbo].[t] AS target", merge);
			Assert.Contains("[order] = @order", merge);
			Assert.DoesNotContain("[c]", merge);
		}
		#endregion
	}
}
