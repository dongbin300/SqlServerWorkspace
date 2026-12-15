using Microsoft.Web.WebView2.Wpf;

using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;
using SqlServerWorkspace.Tests.Infrastructure;
using SqlServerWorkspace.Views;
using SqlServerWorkspace.Views.Controls;

using System.Diagnostics;
using System.Text.Json;
using System.Windows.Controls;

using Xunit.Abstractions;

namespace SqlServerWorkspace.Tests.Perf
{
	/// <summary>
	/// 큰 DB(테이블/프로시저 수만 개)에서 주요 동작에 걸리는 시간을 잰다.
	/// SSW_TEST_SQL 서버의 SSW_PERF_DB 데이터베이스를 쓴다(없으면 건너뜀). 결과는 테스트 출력에 남긴다.
	/// 예) dotnet test --filter "FullyQualifiedName~LargeDatabaseBenchmark" --logger "console;verbosity=detailed"
	/// </summary>
	public class LargeDatabaseBenchmark(ITestOutputHelper output)
	{
		public static string Database => Environment.GetEnvironmentVariable("SSW_PERF_DB") ?? string.Empty;

		private readonly List<string> lines = [];

		private void Report(string name, TimeSpan elapsed, string detail = "")
		{
			var line = $"{name,-48} {elapsed.TotalMilliseconds,10:N1} ms {detail}";
			lines.Add(line);
			output.WriteLine(line);
		}

		private T Measure<T>(string name, Func<T> action, Func<T, string>? detail = null)
		{
			var stopwatch = Stopwatch.StartNew();
			var result = action();
			stopwatch.Stop();
			Report(name, stopwatch.Elapsed, detail?.Invoke(result) ?? string.Empty);
			return result;
		}

		private async Task<T> MeasureAsync<T>(string name, Func<Task<T>> action, Func<T, string>? detail = null)
		{
			var stopwatch = Stopwatch.StartNew();
			var result = await action();
			stopwatch.Stop();
			Report(name, stopwatch.Elapsed, detail?.Invoke(result) ?? string.Empty);
			return result;
		}

		private async Task MeasureAsync(string name, Func<Task> action)
		{
			var stopwatch = Stopwatch.StartNew();
			await action();
			stopwatch.Stop();
			Report(name, stopwatch.Elapsed);
		}

		/// <summary>
		/// 스크롤 한 번마다 레이아웃(항목 실현/측정)에 걸린 시간만 더한다. 그리기 대기(DoEvents)는 화면 갱신 주기에 묶여 있어 빼고 잰다.
		/// </summary>
		private void MeasureScroll(string name, System.Windows.Window window, int count, Action scroll)
		{
			var stopwatch = new Stopwatch();
			for (int i = 0; i < count; i++)
			{
				stopwatch.Start();
				scroll();
				window.UpdateLayout();
				stopwatch.Stop();
				WpfApp.DoEvents();
			}
			Report(name, stopwatch.Elapsed, $"({stopwatch.Elapsed.TotalMilliseconds / count:N1} ms/회)");
		}

		/// <summary>
		/// 레이아웃과 렌더링 대기 작업까지 끝낸다.
		/// </summary>
		private static void Settle(System.Windows.Window window)
		{
			window.UpdateLayout();
			WpfApp.DoEvents();
		}

		private static void EnsureWideTable(SqlManager manager)
		{
			if (manager.Scalar("SELECT OBJECT_ID('dbo.TB_WIDE')") != null)
			{
				return;
			}

			var columns = string.Join(", ", Enumerable.Range(1, 300).Select(i => $"c{i:000} {(i % 3 == 0 ? "NVARCHAR(40)" : i % 3 == 1 ? "INT" : "DECIMAL(18,2)")} NULL"));
			manager.Execute($"CREATE TABLE dbo.TB_WIDE (id INT NOT NULL PRIMARY KEY, {columns})");

			var values = string.Join(", ", Enumerable.Range(1, 300).Select(i => i % 3 == 0 ? $"N'값 {i} ' + CAST(n AS NVARCHAR(10))" : i % 3 == 1 ? $"n * {i}" : $"n * {i}.25"));
			manager.Execute($"WITH n AS (SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) INSERT dbo.TB_WIDE SELECT n, {values} FROM n");
		}

		[PerfFact]
		public void SqlQueries()
		{
			var manager = TestSql.CreateManager(Database);
			manager.Id = $"perf_{Guid.NewGuid():N}";

			for (int round = 1; round <= 2; round++)
			{
				Measure($"[{round}] SelectTableNames", () => manager.SelectTableNames().ToList(), x => $"({x.Count:N0})");
				Measure($"[{round}] SelectViewNames", () => manager.SelectViewNames().ToList(), x => $"({x.Count:N0})");
				Measure($"[{round}] SelectFunctionNames", () => manager.SelectFunctionNames().ToList(), x => $"({x.Count:N0})");
				Measure($"[{round}] SelectProcedureNames", () => manager.SelectProcedureNames().ToList(), x => $"({x.Count:N0})");
				Cache.Invalidate(manager);
				Measure($"[{round}] Cache.GetObjectNames", () => Cache.GetObjectNames(manager));
			}

			var names = Cache.GetObjectNames(manager);
			var table = names.Tables.First(x => x.Contains('.'));
			Measure($"GetTableInfo({table})", () => manager.GetTableInfo(table), x => $"({x.Columns.Count} cols)");
			var procedure = names.Procedures[names.Procedures.Count / 2];
			var definition = Measure($"GetModuleDefinition({procedure})", () => manager.GetModuleDefinition(SqlObjectName.FromDisplayName(procedure))!.Definition);
			Measure("SPReferenceAnalyzer.Analyze x10", () =>
			{
				SPReferences? references = null;
				for (int i = 0; i < 10; i++)
				{
					references = SPReferenceAnalyzer.Analyze(definition, names, procedure);
				}
				return references!;
			}, x => $"({x.Tables.Count} tables)");

			Measure("Autocomplete JSON", () => WebViewManager.BuildAutocompletePayload(names), x => $"({x.Length / 1024.0 / 1024.0:N1} MB)");

			output.WriteLine(string.Join(Environment.NewLine, lines));
		}

		[PerfFact]
		public async Task Breakdown()
		{
			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = TestSql.CreateManager(Database);
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);
					Settle(window);

					ResourceManager.FindNode(TreePath.ForDatabase(connection.Id, Database))!.IsExpanded = true;
					var procedures = TreeViewManager.FindTitleNode(connection.Id, Database, TreeNodeType.ProcedureNode)!;
					await TreeViewManager.ExpandAsync(procedures);
					Settle(window);

					var scrollViewer = TestWindows.Descendants<ScrollViewer>(window.DatabaseTreeView).First();
					MeasureScroll("Tree PageDown x30 (layout)", window, 30, scrollViewer.PageDown);
					MeasureScroll("Tree LineDown x60 (layout)", window, 60, scrollViewer.LineDown);
					Report("Tree realized containers", TimeSpan.Zero, $"({TestWindows.Descendants<TreeViewItem>(window.DatabaseTreeView).Count()})");

					// 에디터: WebView2 초기화와 자동완성 전달을 나눠 잰다.
					var names = await Task.Run(() => Cache.GetObjectNames(connection.ForDatabase(Database)));
					for (int i = 0; i < 3; i++)
					{
						var host = new System.Windows.Window { Width = 600, Height = 400, Left = -20000, Top = -20000, ShowInTaskbar = false };
						var webView = new WebView2();
						host.Content = webView;
						host.Show();
						await MeasureAsync($"InitializeEditorAsync #{i + 1}", async () => Assert.Null(await webView.InitializeEditorAsync(TabManager.UserDataFolder)));
						await MeasureAsync($"SetAutocompleteData #{i + 1}", async () => await webView.SetAutocompleteData(names));
						await MeasureAsync($"FindCompletions #{i + 1}", async () => await webView.FindCompletions("USP_RPT_0"));
						host.Close();
					}

					output.WriteLine(string.Empty);
					output.WriteLine(string.Join(Environment.NewLine, lines));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}

		[PerfFact]
		public async Task TreeAndTabs()
		{
			var setup = TestSql.CreateManager(Database);
			EnsureWideTable(setup);

			await WpfApp.RunAsync(async () =>
			{
				var window = TestWindows.CreateMainWindow();
				try
				{
					var connection = TestSql.CreateManager(Database);
					ResourceManager.Connections.Add(connection);
					ResourceManager.RegisterConnection(connection);
					Settle(window);

					ResourceManager.FindNode(TreePath.ForDatabase(connection.Id, Database))!.IsExpanded = true;
					var procedures = TreeViewManager.FindTitleNode(connection.Id, Database, TreeNodeType.ProcedureNode)!;
					var tables = TreeViewManager.FindTitleNode(connection.Id, Database, TreeNodeType.TableNode)!;

					await MeasureAsync("Expand Procedure title", async () =>
					{
						await TreeViewManager.ExpandAsync(procedures);
						Settle(window);
					});
					await MeasureAsync("Expand Table title", async () =>
					{
						await TreeViewManager.ExpandAsync(tables);
						Settle(window);
					});

					var scrollViewer = TestWindows.Descendants<ScrollViewer>(window.DatabaseTreeView).First();
					MeasureScroll("Tree PageDown x30 (layout)", window, 30, scrollViewer.PageDown);
					Report("Tree realized containers", TimeSpan.Zero, $"({TestWindows.Descendants<TreeViewItem>(window.DatabaseTreeView).Count()})");
					Measure("Tree ScrollToEnd", () =>
					{
						scrollViewer.ScrollToEnd();
						Settle(window);
						return scrollViewer.VerticalOffset;
					});
					Measure("Tree ScrollToHome", () =>
					{
						scrollViewer.ScrollToHome();
						Settle(window);
						return scrollViewer.VerticalOffset;
					});

					Measure("Filter add keyword 'RPT_0001'", () =>
					{
						window.AddKeyword("RPT_0001");
						Settle(window);
						return 0;
					});
					Measure("Filter remove keyword", () =>
					{
						window.RemoveKeyword("RPT_0001");
						Settle(window);
						return 0;
					});

					var last = procedures.Children[^1];
					Measure("SelectNode(last procedure)", () =>
					{
						window.SelectNode(last);
						Settle(window);
						return 0;
					});

					await MeasureAsync("Refresh Procedure title", async () =>
					{
						await TreeViewManager.RefreshAsync(procedures);
						Settle(window);
					});

					var middle = procedures.Children[procedures.Children.Count / 2];
					await MeasureAsync("Expand procedure node (references)", async () =>
					{
						await TreeViewManager.ExpandAsync(middle);
						Settle(window);
					});

					// Quick Open
					var databaseNode = ResourceManager.FindNode(TreePath.ForDatabase(connection.Id, Database))!;
					var quickOpen = new QuickOpenView { CurrentDatabaseNode = databaseNode, Left = -20000, Top = -20000, ShowInTaskbar = false };
					quickOpen.Show();
					await MeasureAsync("QuickOpen LoadNodesAsync", async () =>
					{
						await quickOpen.LoadNodesAsync();
						Settle(quickOpen);
					});
					foreach (var text in new[] { "U", "US", "USP", "USP_RPT", "USP_RPT_0001" })
					{
						Measure($"QuickOpen filter '{text}'", () =>
						{
							quickOpen.FilterTextBox.Text = text;
							quickOpen.ApplyFilter();
							Settle(quickOpen);
							return quickOpen.ItemListBox.Items.Count;
						}, x => $"({x:N0})");
					}
					quickOpen.Close();

					// 에디터 탭: 첫 탭은 WebView2 환경과 Monaco(CDN) 로딩이 들어간다.
					for (int i = 0; i < 3; i++)
					{
						var name = procedures.Children[i * 1000].Name;
						await MeasureAsync($"Open procedure tab #{i + 1}", async () =>
						{
							var document = await window.EntryDocumentPane.OpenObjectTabAsync(connection, Database, name, TreeNodeType.ProcedureNode);
							var context = (EditorTabContext)((WebView2)document!.Content).Tag;
							Assert.True(await context.Loaded.WaitAsync(TimeSpan.FromSeconds(120)));
							Settle(window);
						});
					}

					// 테이블 탭: 300컬럼 x 2000행
					TableViewControl? control = null;
					await MeasureAsync("Open TB_WIDE tab (300 cols x 2000 rows)", async () =>
					{
						var document = await window.EntryDocumentPane.OpenObjectTabAsync(connection, Database, "TB_WIDE", TreeNodeType.TableNode);
						control = (TableViewControl)document!.Content;
						Assert.True(await control.InitialLoad.WaitAsync(TimeSpan.FromSeconds(120)));
						Settle(window);
					});

					var gridScroll = TestWindows.Descendants<ScrollViewer>(control!.TableDataGrid).First();
					MeasureScroll("Grid PageDown x20 (layout)", window, 20, gridScroll.PageDown);
					MeasureScroll("Grid PageRight x20 (layout)", window, 20, gridScroll.PageRight);

					output.WriteLine(string.Empty);
					output.WriteLine(string.Join(Environment.NewLine, lines));
				}
				finally
				{
					TestWindows.Close(window);
				}
			});
		}
	}

	public sealed class PerfFactAttribute : FactAttribute
	{
		public PerfFactAttribute()
		{
			if (!TestSql.IsAvailable || string.IsNullOrEmpty(LargeDatabaseBenchmark.Database))
			{
				Skip = "SSW_TEST_SQL과 SSW_PERF_DB(큰 DB 이름)가 있어야 성능 측정을 한다";
			}
		}
	}
}
