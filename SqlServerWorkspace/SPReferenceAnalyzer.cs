using SqlServerWorkspace.Data;
using SqlServerWorkspace.DataModels;
using SqlServerWorkspace.Enums;

namespace SqlServerWorkspace
{
	/// <summary>
	/// 프로시저 본문이 참조하는 테이블/뷰/함수/프로시저를 찾는다. 파서가 아닌 휴리스틱이다.
	/// 본문에서 주석을 지우고 식별자 집합을 만든 뒤 객체 이름 목록과 대조한다.
	/// </summary>
	public static class SPReferenceAnalyzer
	{
		/// <summary>
		/// 본문 텍스트만으로 참조를 분석한다(DB 접근 없음).
		/// </summary>
		/// <param name="currentProcedureName">분석 대상 프로시저의 표시 이름. 자기 자신은 참조에서 뺀다.</param>
		public static SPReferences Analyze(string spText, ObjectNames objectNames, string currentProcedureName)
		{
			// 예전에는 테이블 하나당 정규식 25개를 돌렸다.
			// 테이블이 1000개면 SP 하나 열 때 25,000번 매칭이 UI 스레드에서 돌아 눈에 띄게 느렸다.
			// 본문을 한 번만 훑어 식별자 집합을 만들고, 그 식별자로 이름 색인을 찾는다.
			// (개체 목록 전체를 돌며 이름을 하나씩 해석하던 방식은 개체가 수만 개면 분석 한 번에 수십 ms가 걸렸다.)
			var identifiers = ExtractIdentifiers(SqlScript.StripComments(spText ?? string.Empty));
			var current = SqlObjectName.FromDisplayName(currentProcedureName ?? string.Empty);
			var index = objectNames.Index;

			var found = new List<ObjectNameIndex.Entry>();
			foreach (var identifier in identifiers)
			{
				if (!index.TryGet(identifier, out var entries))
				{
					continue;
				}

				foreach (var entry in entries)
				{
					// dbo 개체는 이름만, 다른 스키마 개체는 스키마와 이름이 모두 본문에 있어야 참조로 본다.
					if (!entry.Schema.Equals(SqlObjectName.DefaultSchema, StringComparison.OrdinalIgnoreCase) && !identifiers.Contains(entry.Schema))
					{
						continue;
					}

					if (entry.Type == TreeNodeType.ProcedureNode
						&& entry.Schema.Equals(current.Schema, StringComparison.OrdinalIgnoreCase)
						&& entry.Name.Equals(current.Name, StringComparison.OrdinalIgnoreCase))
					{
						continue;
					}

					found.Add(entry);
				}
			}

			// 목록(dbo 먼저, 이름순)과 같은 순서로 돌려준다.
			var references = new SPReferences();
			foreach (var entry in found.OrderBy(x => x.Position))
			{
				var list = entry.Type switch
				{
					TreeNodeType.TableNode => references.Tables,
					TreeNodeType.ViewNode => references.Views,
					TreeNodeType.FunctionNode => references.Functions,
					_ => references.Procedures
				};
				list.Add(entry.DisplayName);
			}

			return references;
		}

		/// <summary>
		/// SQL 본문에서 식별자로 볼 수 있는 토큰만 뽑아 집합으로 만든다.
		/// 대괄호와 스키마 접두사는 구분자로 취급되므로 [dbo].[foo] 형태도 foo로 잡힌다.
		/// 대괄호 안의 공백 포함 이름([order detail])은 통째로 하나의 식별자로 넣는다.
		/// </summary>
		internal static HashSet<string> ExtractIdentifiers(string sqlText)
		{
			var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var start = -1;

			for (int i = 0; i <= sqlText.Length; i++)
			{
				if (i < sqlText.Length && sqlText[i] == '[')
				{
					var close = sqlText.IndexOf(']', i + 1);
					if (close > i)
					{
						if (start >= 0)
						{
							identifiers.Add(sqlText[start..i]);
							start = -1;
						}

						var quoted = sqlText[(i + 1)..close];
						if (quoted.Length > 0)
						{
							identifiers.Add(quoted);
						}

						i = close;
						continue;
					}
				}

				var isIdentifierChar = i < sqlText.Length && (char.IsLetterOrDigit(sqlText[i]) || sqlText[i] == '_' || sqlText[i] == '#' || sqlText[i] == '@' || sqlText[i] == '$');

				if (isIdentifierChar)
				{
					if (start < 0)
					{
						start = i;
					}
					continue;
				}

				if (start >= 0)
				{
					identifiers.Add(sqlText[start..i]);
					start = -1;
				}
			}

			return identifiers;
		}

		/// <summary>
		/// 프로시저 노드 아래에 붙일 참조 노드를 만든다. 경로는 프로시저 노드 경로 아래로 이어진다.
		/// </summary>
		public static List<TreeNode> BuildReferenceNodes(TreeNode procedureNode, SPReferences references)
		{
			var nodes = new List<TreeNode>();

			foreach (var table in references.Tables)
			{
				nodes.Add(new TreeNode(table, TreeNodeType.TableNode, TreePath.Combine(procedureNode.Path, table), ResourceManager.TableIcon, ResourceManager.TableIconColor));
			}

			foreach (var view in references.Views)
			{
				nodes.Add(new TreeNode(view, TreeNodeType.ViewNode, TreePath.Combine(procedureNode.Path, view), ResourceManager.ViewIcon, ResourceManager.ViewIconColor));
			}

			foreach (var function in references.Functions)
			{
				nodes.Add(new TreeNode(function, TreeNodeType.FunctionNode, TreePath.Combine(procedureNode.Path, function), ResourceManager.FunctionIcon, ResourceManager.FunctionIconColor));
			}

			foreach (var procedure in references.Procedures)
			{
				nodes.Add(new TreeNode(procedure, TreeNodeType.ProcedureNode, TreePath.Combine(procedureNode.Path, procedure), ResourceManager.ProcedureIcon, ResourceManager.ProcedureIconColor));
			}

			return nodes;
		}
	}

	public class SPReferences
	{
		public List<string> Tables { get; set; } = [];
		public List<string> Views { get; set; } = [];
		public List<string> Functions { get; set; } = [];
		public List<string> Procedures { get; set; } = [];

		public bool HasAnyReferences()
		{
			return Tables.Count != 0 || Views.Count != 0 || Functions.Count != 0 || Procedures.Count != 0;
		}
	}
}
