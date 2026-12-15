using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Extensions;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views;
using SqlServerWorkspace.Views.CustomControls;

using System.IO;
using System.Text.Json;
using System.Windows.Input;

namespace SqlServerWorkspace.Tests.Unit
{
	public class MiscUnitTests
	{
		[Theory]
		[InlineData("plain")]
		[InlineData("C:\\temp\\new")]
		[InlineData("it's \"quoted\"")]
		[InlineData("line1\r\nline2\n\ttab")]
		[InlineData("한글 \u2028 \u2029 </script>")]
		[InlineData("\\n is not a newline")]
		[InlineData("")]
		public void ToJavaScriptString_IsAValidJsonStringLiteral(string text)
		{
			var literal = WebViewManager.ToJavaScriptString(text);

			Assert.StartsWith("\"", literal);
			Assert.EndsWith("\"", literal);
			Assert.Equal(text, JsonSerializer.Deserialize<string>(literal));
			// 실제 줄바꿈 문자가 리터럴에 그대로 들어가면 JS 구문 오류가 난다.
			Assert.DoesNotContain('\n', literal);
			Assert.DoesNotContain('\r', literal);
			// U+2028/U+2029가 그대로 들어가면 WebView2의 ExecuteScriptAsync가 응답하지 않는다. 결과는 순수 ASCII여야 한다.
			Assert.All(literal, c => Assert.InRange(c, (char)0x20, (char)0x7E));
		}

		[Fact]
		public void QuickOpen_BuildNodes_UsesCanonicalPaths()
		{
			var nodes = QuickOpenView.BuildNodes("srv_x", "db", new ObjectNames
			{
				Tables = ["t"],
				Views = ["v"],
				Functions = ["f"],
				Procedures = ["sales.p"]
			});

			Assert.Equal(["srv_x/db/Table/t", "srv_x/db/View/v", "srv_x/db/Function/f", "srv_x/db/Procedure/sales.p"], nodes.Select(x => x.Path));
			Assert.Equal([TreeNodeType.TableNode, TreeNodeType.ViewNode, TreeNodeType.FunctionNode, TreeNodeType.ProcedureNode], nodes.Select(x => x.Type));
			Assert.All(nodes, x => Assert.Equal("db", x.GetDatabaseName()));
		}

		[Fact]
		public void QuickOpen_Filter_PrefixMatchesFirst()
		{
			var nodes = QuickOpenView.BuildNodes("srv_x", "db", new ObjectNames { Procedures = ["x_order", "order_list", "orders", "users"] });

			var filtered = QuickOpenView.Filter(nodes, " ORDER ");

			Assert.Equal(["order_list", "orders", "x_order"], filtered.Select(x => x.Name));
			Assert.Equal(4, QuickOpenView.Filter(nodes, "").Count);
		}

		[Fact]
		public void QuickOpen_Filter_StopsAtTheLimitKeepingPrefixMatchesFirst()
		{
			var nodes = QuickOpenView.BuildNodes("srv_x", "db", new ObjectNames { Procedures = ["a_obj", "obj_1", "b_obj", "obj_2", "obj_3"] });

			Assert.Equal(["obj_1", "obj_2"], QuickOpenView.Filter(nodes, "obj", 2).Select(x => x.Name));
			Assert.Equal(["obj_1", "obj_2", "obj_3", "a_obj"], QuickOpenView.Filter(nodes, "obj", 4).Select(x => x.Name));
			Assert.Equal(["a_obj", "obj_1"], QuickOpenView.Filter(nodes, "", 2).Select(x => x.Name));
		}

		[Fact]
		public void IconCache_SharesFrozenInstances()
		{
			WpfApp.Run(() =>
			{
				// 예전에는 노드마다(스크롤로 컨테이너가 재사용될 때마다) 아이콘 경로 문자열을 다시 해석했다.
				var geometry = IconCache.GetGeometry(ResourceManager.TableIcon);
				Assert.NotNull(geometry);
				Assert.True(geometry.IsFrozen);
				Assert.Same(geometry, IconCache.GetGeometry(ResourceManager.TableIcon));

				var brush = IconCache.GetBrush("#12AB34");
				Assert.NotNull(brush);
				Assert.True(brush.IsFrozen);
				Assert.Same(brush, IconCache.GetBrush("#12ab34"));

				Assert.Null(IconCache.GetGeometry(string.Empty));
				Assert.Null(IconCache.GetBrush(string.Empty));

				var a = new TreeNode("a", TreeNodeType.TableNode, "srv/db/Table/a", ResourceManager.TableIcon, ResourceManager.TableIconColor);
				var b = new TreeNode("b", TreeNodeType.TableNode, "srv/db/Table/b", ResourceManager.TableIcon, ResourceManager.TableIconColor);
				Assert.Same(a.IconGeometry, b.IconGeometry);
				Assert.Same(a.IconBrush, b.IconBrush);

				var changed = new List<string?>();
				a.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
				a.SvgData = ResourceManager.ViewIcon;
				a.SvgColor = ResourceManager.ViewIconColor;
				Assert.Contains(nameof(TreeNode.IconGeometry), changed);
				Assert.Contains(nameof(TreeNode.IconBrush), changed);
				Assert.Same(IconCache.GetGeometry(ResourceManager.ViewIcon), a.IconGeometry);
			});
		}

		[Fact]
		public void CellDisplay_ShowsNullAndBinary()
		{
			var culture = System.Globalization.CultureInfo.InvariantCulture;
			object Display(object? value) => CellDisplayConverter.Instance.Convert(value!, typeof(string), null!, culture);

			// 예전에는 NULL과 빈 문자열이 똑같이 빈 칸이었고, 바이너리는 System.Byte[]로 보였다.
			Assert.Equal("NULL", Display(DBNull.Value));
			Assert.Equal("NULL", Display(null));
			Assert.Equal(string.Empty, Display(string.Empty));
			Assert.Equal("0x0102FF", Display(new byte[] { 1, 2, 255 }));
			Assert.Equal($"0x{new string('0', 128)}…", Display(new byte[100]));
			Assert.Equal(5, Display(5));

			Assert.Equal(true, IsNullConverter.Instance.Convert(DBNull.Value, typeof(object), null!, culture));
			Assert.Equal(false, IsNullConverter.Instance.Convert(string.Empty, typeof(object), null!, culture));
		}

		[Fact]
		public void DarkTitleBar_NeedsAWindowHandle()
		{
			WpfApp.Run(() =>
			{
				var window = new System.Windows.Window { Left = -20000, Top = -20000, Width = 200, Height = 100, ShowInTaskbar = false, ShowActivated = false };
				Assert.False(WindowTheme.UseDarkTitleBar(window));

				window.Show();
				try
				{
					// 어두운 제목 표시줄은 Windows 10 1809(17763) 이상에서 된다. 그보다 오래된 Windows는 조용히 넘어간다.
					if (Environment.OSVersion.Version.Build >= 17763)
					{
						Assert.True(WindowTheme.UseDarkTitleBar(window));
					}
				}
				finally
				{
					window.Close();
				}
			});
		}

		[Fact]
		public void StatusBar_FormatsElapsedTime()
		{
			Assert.Equal($"{0.0:0.0}초", MainWindow.FormatElapsed(TimeSpan.Zero));
			Assert.Equal($"{2.5:0.0}초", MainWindow.FormatElapsed(TimeSpan.FromMilliseconds(2500)));
			Assert.Equal("1분 15초", MainWindow.FormatElapsed(TimeSpan.FromSeconds(75)));
			Assert.Equal("61분 0초", MainWindow.FormatElapsed(TimeSpan.FromMinutes(61)));
		}

		[Fact]
		public void ExternalExplorer_SearchKeywords_IsNotGreedy()
		{
			// 예전에는 .*가 한 줄의 첫 따옴표부터 마지막 따옴표까지 한 덩어리로 잡았다.
			var text = "call(\"usp_a\", x, \"usp_b\"); other(\"nope\")";

			var found = ExternalExplorerView.SearchKeywords(text, "usp_*");

			Assert.Equal(["usp_a", "usp_b"], found.OrderBy(x => x));
			Assert.Empty(ExternalExplorerView.SearchKeywords(text, ""));
		}

		[Fact]
		public void ExternalExplorer_GetReferencedTables()
		{
			var body = "SELECT * FROM [dbo].[Users] u JOIN sales.Orders o ON 1=1 -- FROM commented\nINSERT INTO #tmp SELECT * FROM @tv\nUPDATE logs SET a = 1";

			var tables = ExternalExplorerView.GetReferencedTables(body);

			Assert.Equal(["logs", "sales.Orders", "Users"], tables.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
		}

		[Fact]
		public void ExternalExplorer_FilterList()
		{
			Assert.Equal(["Abc"], ExternalExplorerView.FilterList(["Abc", "xyz"], "b"));
			Assert.Equal(2, ExternalExplorerView.FilterList(["Abc", "xyz"], "").Count);
		}

		[Fact]
		public void SafeFile_ReadMissing_ReturnsNull()
		{
			Assert.Null(SafeFile.TryReadAllText(Path.Combine(TestEnvironment.DataDirectory, $"missing-{Guid.NewGuid():N}.json")));
		}

		[Fact]
		public void SafeFile_WriteThenRead_AndNoTempFileLeft()
		{
			var path = Path.Combine(TestEnvironment.DataDirectory, $"safe-{Guid.NewGuid():N}.json");

			Assert.True(SafeFile.TryWriteAllText(path, "첫 번째", out _));
			Assert.True(SafeFile.TryWriteAllText(path, "두 번째", out _));

			Assert.Equal("두 번째", SafeFile.TryReadAllText(path));
			Assert.False(File.Exists($"{path}.{Environment.ProcessId}.tmp"));
		}

		[Fact]
		public void SafeFile_ConcurrentWriters_DoNotThrow()
		{
			var path = Path.Combine(TestEnvironment.DataDirectory, $"concurrent-{Guid.NewGuid():N}.json");

			Parallel.For(0, 20, i => SafeFile.TryWriteAllText(path, $"value {i}", out _));

			Assert.StartsWith("value ", SafeFile.TryReadAllText(path));
		}

		[Fact]
		public void EnumExtension_ParsesLooseNames()
		{
			Assert.Equal(AuthenticationType.SqlServerAuthentication, "SQL Server Authentication".ToAuthenticationType());
			Assert.Equal(AuthenticationType.WindowsAuthentication, "windows_authentication".ToAuthenticationType());
			Assert.Throws<ArgumentException>(() => "nope".ToAuthenticationType());
		}

		[Fact]
		public void Autocomplete_SendsOnlyNamesByKind()
		{
			// 예전에는 이름마다 제안 객체를 만들어 보내 개체가 수만 개면 수 MB가 됐다. 이제 종류별 이름 배열만 보낸다.
			var json = WebViewManager.BuildAutocompletePayload(new ObjectNames { Tables = ["t"], Views = ["v"], Functions = ["f"], Procedures = ["sales.p"] });

			Assert.Equal("""{"t":["t"],"v":["v"],"f":["f"],"p":["sales.p"]}""", json);
		}

		[Fact]
		public void TabKey_DistinguishesDatabaseAndServer()
		{
			var a = TabManager.GetTabKey("srv_1", "dev", TreeNodeType.ProcedureNode, "usp_x");
			var b = TabManager.GetTabKey("srv_1", "prod", TreeNodeType.ProcedureNode, "usp_x");
			var c = TabManager.GetTabKey("srv_2", "dev", TreeNodeType.ProcedureNode, "usp_x");
			var d = TabManager.GetTabKey("srv_1", "dev", TreeNodeType.ViewNode, "usp_x");

			Assert.Equal(4, new[] { a, b, c, d }.Distinct().Count());
		}

		[Theory]
		[InlineData(new[] { "a", "b" }, new[] { "b", "a" }, false)]
		[InlineData(new[] { "ID" }, new[] { "id" }, false)]
		[InlineData(new[] { "a" }, new[] { "a", "b" }, true)]
		[InlineData(new string[0], new[] { "a" }, true)]
		[InlineData(new string[0], new string[0], false)]
		public void TableEdit_PrimaryKeyChange_IgnoresOrderAndCase(string[] checkedKeys, string[] currentKeys, bool expected)
		{
			// 예전에는 순서까지 비교해, 순서만 달라도 PK를 다시 만들면서 참조하는 외래키를 전부 지웠다.
			Assert.Equal(expected, TableEditView.IsPrimaryKeyChanged(checkedKeys, currentKeys));
		}

		[Fact]
		public void TableSaveResult_Messages()
		{
			Assert.Equal("I: 1, U: 2, D: 3", TableSaveResult.Ok(1, 2, 3).Message);
			Assert.True(TableSaveResult.Ok(0, 1, 0).HasChanges);
			Assert.False(TableSaveResult.Ok(0, 0, 0).HasChanges);
			Assert.False(TableSaveResult.Fail("x").Success);
		}

		[Fact]
		public void TransactionWarning_CoversRolledBackAndUnknown()
		{
			Assert.Equal(string.Empty, new MultipleQueryResult().TransactionWarning);
			Assert.Equal(SqlManager.OpenTransactionMessage, new MultipleQueryResult { RolledBackTransactionCount = 2 }.TransactionWarning);
			// 롤백 명령이 실패해도(예전에는 0으로 보고) 알린다.
			Assert.Equal(SqlManager.TransactionStateUnknownMessage, new MultipleQueryResult { RolledBackTransactionCount = -1 }.TransactionWarning);
		}

		[Theory]
		[InlineData(Key.Cancel, Key.None, ModifierKeys.Control, true)]
		[InlineData(Key.System, Key.Pause, ModifierKeys.Alt, true)]
		[InlineData(Key.System, Key.Cancel, ModifierKeys.Alt, true)]
		[InlineData(Key.Pause, Key.None, ModifierKeys.Alt, true)]
		[InlineData(Key.Pause, Key.None, ModifierKeys.None, false)]
		[InlineData(Key.F5, Key.None, ModifierKeys.None, false)]
		[InlineData(Key.System, Key.F4, ModifierKeys.Alt, false)]
		public void CancelKey_IsAltOrCtrlBreak(Key key, Key systemKey, ModifierKeys modifiers, bool expected)
		{
			Assert.Equal(expected, TabManager.IsCancelKey(key, systemKey, modifiers));
		}

		[Theory]
		[InlineData("SELECT * FROM t", true, "")]
		[InlineData("SELECT * FROM dev.dbo.t", true, "")]
		[InlineData("SELECT * FROM DEV..t", true, "")]
		// 예전에는 DB 부분을 버리고 이 탭의 DB에서 같은 이름 테이블을 찾아, 다른 DB의 행을 고친 결과가 이 DB에 저장됐다.
		[InlineData("SELECT * FROM prod.dbo.t", false, "prod")]
		[InlineData("SELECT * FROM prod..t", false, "prod")]
		[InlineData("SELECT * FROM srv.dev.dbo.t", false, "srv")]
		[InlineData("SELECT * FROM t JOIN u ON 1 = 1", false, "조인")]
		public void TableTab_SaveTarget_MustBeThisDatabase(string query, bool expected, string reasonPart)
		{
			var manager = new SqlManager(AuthenticationType.WindowsAuthentication, "s") { CurrentDatabase = "dev" };

			var target = Views.Controls.TableViewControl.FindSaveTarget(query, manager, out var reason);

			Assert.Equal(expected, target != null);
			Assert.Contains(reasonPart, reason);
		}
	}
}
