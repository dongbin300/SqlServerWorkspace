using System.Text;
using System.Text.RegularExpressions;

namespace SqlServerWorkspace.Data
{
	/// <summary>
	/// 프로시저/함수/뷰 정의문의 머리(CREATE [OR ALTER] PROC... 이름)를 찾은 결과.
	/// </summary>
	public sealed record SqlObjectHeader(
		int KeywordStart,
		int KeywordEnd,
		bool IsCreateOrAlter,
		bool IsAlter,
		string ObjectKind,
		int NameStart,
		int NameEnd,
		string RawName)
	{
		public SqlObjectName Name => SqlObjectName.Parse(RawName);
	}

	/// <summary>
	/// 조회의 FROM 테이블. 이름에 적힌 DB/서버 부분도 그대로 둔다(없으면 빈 문자열).
	/// </summary>
	public sealed record SqlTableReference(SqlObjectName Name, string Database, string Server);

	/// <summary>
	/// 개체 탭 저장(Ctrl+S)에서 실행할 배치. Problem이 있으면 저장하지 않는다. SkippedBatches는 건너뛴 배치 번호(1부터).
	/// </summary>
	public sealed record ObjectSaveScript(IReadOnlyList<string> Batches, IReadOnlyList<int> SkippedBatches, string? Problem)
	{
		public static ObjectSaveScript Fail(string problem) => new([], [], problem);
	}

	/// <summary>
	/// T-SQL 텍스트를 다루는 도우미. 주석과 문자열 리터럴을 건너뛰며 읽으므로
	/// 본문 안의 'create procedure' 같은 문자열이나 주석 속 GO를 잘못 건드리지 않는다.
	/// </summary>
	public static partial class SqlScript
	{
		/// <summary>
		/// 주석을 건너뛴 첫 구문이 CREATE/ALTER [OR ALTER] (PROC|PROCEDURE|FUNCTION|VIEW|TRIGGER) 이름 형태면 그 위치를 돌려준다.
		/// </summary>
		public static SqlObjectHeader? FindObjectHeader(string sql)
		{
			if (string.IsNullOrEmpty(sql))
			{
				return null;
			}

			var position = SkipTrivia(sql, 0);
			var firstStart = position;
			var first = ReadWord(sql, ref position);

			bool isAlter;
			if (first.Equals("CREATE", StringComparison.OrdinalIgnoreCase))
			{
				isAlter = false;
			}
			else if (first.Equals("ALTER", StringComparison.OrdinalIgnoreCase))
			{
				isAlter = true;
			}
			else
			{
				return null;
			}

			var keywordEnd = position;
			var isCreateOrAlter = false;

			position = SkipTrivia(sql, position);
			var lookahead = position;
			var next = ReadWord(sql, ref lookahead);

			if (!isAlter && next.Equals("OR", StringComparison.OrdinalIgnoreCase))
			{
				lookahead = SkipTrivia(sql, lookahead);
				var alterWord = ReadWord(sql, ref lookahead);
				if (!alterWord.Equals("ALTER", StringComparison.OrdinalIgnoreCase))
				{
					return null;
				}

				isCreateOrAlter = true;
				keywordEnd = lookahead;
				position = SkipTrivia(sql, lookahead);
				lookahead = position;
				next = ReadWord(sql, ref lookahead);
			}

			var kind = next.ToUpperInvariant() switch
			{
				"PROC" or "PROCEDURE" => "PROCEDURE",
				"FUNCTION" => "FUNCTION",
				"VIEW" => "VIEW",
				"TRIGGER" => "TRIGGER",
				_ => string.Empty
			};

			if (kind.Length == 0)
			{
				return null;
			}

			position = SkipTrivia(sql, lookahead);
			var nameStart = position;
			var nameEnd = ReadMultipartName(sql, position);
			if (nameEnd <= nameStart)
			{
				return null;
			}

			return new SqlObjectHeader(firstStart, keywordEnd, isCreateOrAlter, isAlter, kind, nameStart, nameEnd, sql[nameStart..nameEnd]);
		}

		/// <summary>
		/// 정의문 머리의 CREATE만 ALTER로 바꾼다. 본문의 문자열/주석은 건드리지 않는다.
		/// CREATE OR ALTER나 이미 ALTER인 경우, 머리를 못 찾은 경우는 그대로 둔다.
		/// actualName을 주면 머리의 이름이 실제 이름과 다르거나 스키마가 없을 때 실제 이름(스키마 포함)으로 바꾼다.
		/// - sp_rename(SSMS의 이름 바꾸기 포함)으로 바뀐 개체는 정의문 머리에 옛 이름이 남아 있어, 그대로 저장하면 옛 이름으로 ALTER가 나갔다.
		/// - 스키마 없는 ALTER는 서버가 접속 사용자의 기본 스키마부터 찾는다. 기본 스키마가 sales인 계정으로 dbo.usp_x를 저장하면 sales.usp_x가 바뀌었다.
		/// </summary>
		public static string ToAlterStatement(string definition, SqlObjectName? actualName = null)
		{
			var header = FindObjectHeader(definition);
			if (header == null)
			{
				return definition;
			}

			if (actualName is SqlObjectName name && (string.IsNullOrEmpty(header.Name.Schema) || !IsSameObject(header.Name, name)))
			{
				return ReplaceObjectName(definition, name, asAlter: true)!;
			}

			if (header.IsAlter || header.IsCreateOrAlter)
			{
				return definition;
			}

			return string.Concat(definition.AsSpan(0, header.KeywordStart), "ALTER", definition.AsSpan(header.KeywordEnd));
		}

		/// <summary>
		/// 정의문 머리의 객체 이름을 바꾼다. 머리를 못 찾으면 null.
		/// 기본은 복제용으로 머리를 항상 CREATE로 만든다(CREATE OR ALTER면 같은 이름의 개체를 조용히 덮어쓴다).
		/// asAlter면 CREATE를 ALTER로 바꾼다(ALTER, CREATE OR ALTER는 그대로).
		/// </summary>
		public static string? ReplaceObjectName(string definition, SqlObjectName newName, bool asAlter = false)
		{
			var header = FindObjectHeader(definition);
			if (header == null)
			{
				return null;
			}

			var keyword = definition[header.KeywordStart..header.KeywordEnd];
			if (!asAlter && (header.IsAlter || header.IsCreateOrAlter))
			{
				keyword = "CREATE";
			}
			else if (asAlter && !header.IsAlter && !header.IsCreateOrAlter)
			{
				keyword = "ALTER";
			}

			var builder = new StringBuilder(definition.Length + 32);
			builder.Append(definition, 0, header.KeywordStart);
			builder.Append(keyword);
			builder.Append(definition, header.KeywordEnd, header.NameStart - header.KeywordEnd);
			builder.Append(newName.Quoted);
			builder.Append(definition, header.NameEnd, definition.Length - header.NameEnd);
			return builder.ToString();
		}

		/// <summary>
		/// 정의문 머리에 적힌 이름이 그 개체를 가리키는지. 스키마를 안 적었으면 dbo로 본다. 대소문자는 무시한다.
		/// </summary>
		public static bool IsSameObject(SqlObjectName written, SqlObjectName actual)
		{
			var left = written.WithDefaultSchema();
			var right = actual.WithDefaultSchema();
			return left.Schema.Equals(right.Schema, StringComparison.OrdinalIgnoreCase) && left.Name.Equals(right.Name, StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// DB에서 읽은 정의를 편집기에 넣을 스크립트로 만든다(머리는 실제 이름의 ALTER).
		/// ANSI_NULLS/QUOTED_IDENTIFIER가 꺼진 채 만들어진 개체는 그 설정을 앞에 붙인다(SSMS 스크립트와 같은 방식).
		/// 붙이지 않으면 저장하는 순간 설정이 켜진 채로 바뀌어 = NULL 비교나 큰따옴표 문자열의 뜻이 달라졌다.
		/// </summary>
		public static string BuildEditorScript(string definition, SqlObjectName actualName, bool usesAnsiNulls = true, bool usesQuotedIdentifier = true)
		{
			var script = ToAlterStatement(NormalizeNewLines(definition), actualName);
			if (usesAnsiNulls && usesQuotedIdentifier)
			{
				return script;
			}

			return $"SET ANSI_NULLS {(usesAnsiNulls ? "ON" : "OFF")}\r\nGO\r\nSET QUOTED_IDENTIFIER {(usesQuotedIdentifier ? "ON" : "OFF")}\r\nGO\r\n{script}";
		}

		/// <summary>
		/// 개체 탭에서 저장(Ctrl+S)할 배치를 고른다.
		/// - 정의(CREATE/ALTER 머리)가 하나 이상 있고 모두 이 탭의 개체여야 한다. 다른 개체를 가리키면 저장하지 않는다(Problem).
		/// - 실행하는 것은 정의, SET ANSI_NULLS/QUOTED_IDENTIFIER, 확장 속성 프로시저(sp_add/update/dropextendedproperty) 배치뿐이다.
		///   나머지(정의 뒤에 적어 둔 테스트용 EXEC, DROP 등)는 건너뛰고 SkippedBatches에 번호(1부터)를 남긴다.
		///   예전에는 편집기 전체를 실행해, 저장하는 순간 GO 뒤에 적어 둔 EXEC dbo.usp_purge 같은 문장까지 실행됐다.
		/// - 스키마 없는 머리는 이 탭의 스키마를 붙인다(서버가 기본 스키마의 같은 이름 개체를 바꾸지 않게).
		/// </summary>
		/// <param name="objectKind">PROCEDURE / FUNCTION / VIEW</param>
		public static ObjectSaveScript PrepareObjectSaveScript(string script, string objectKind, SqlObjectName objectName)
		{
			var batches = new List<string>();
			var skipped = new List<int>();
			var hasDefinition = false;

			var allBatches = SplitBatches(script);
			for (int i = 0; i < allBatches.Count; i++)
			{
				var batch = allBatches[i];
				var header = FindObjectHeader(batch);
				if (header != null)
				{
					if (!header.ObjectKind.Equals(objectKind, StringComparison.OrdinalIgnoreCase) || !IsSameObject(header.Name, objectName))
					{
						return ObjectSaveScript.Fail($"편집기의 {header.ObjectKind} {header.Name.DisplayName}은(는) 이 탭의 개체({objectName.DisplayName})가 아닙니다. 다른 개체를 만들거나 바꾸려면 쿼리 탭에서 실행(F5)하세요.");
					}

					batches.Add(string.IsNullOrEmpty(header.Name.Schema)
						? string.Concat(batch.AsSpan(0, header.NameStart), objectName.WithDefaultSchema().Quoted, batch.AsSpan(header.NameEnd))
						: batch);
					hasDefinition = true;
				}
				else if (IsSessionSettingBatch(batch) || IsExtendedPropertyBatch(batch))
				{
					batches.Add(batch);
				}
				else
				{
					skipped.Add(i + 1);
				}
			}

			if (!hasDefinition)
			{
				return ObjectSaveScript.Fail($"저장할 정의(ALTER {objectKind} {objectName.DisplayName})를 찾지 못했습니다. 스크립트를 실행하려면 F5를 쓰세요.");
			}

			return new ObjectSaveScript(batches, skipped, null);
		}

		/// <returns>저장해도 되면 null, 아니면 이유</returns>
		public static string? ValidateObjectSaveScript(string script, string objectKind, SqlObjectName objectName)
		{
			return PrepareObjectSaveScript(script, objectKind, objectName).Problem;
		}

		/// <summary>
		/// SET ANSI_NULLS / SET QUOTED_IDENTIFIER (ON|OFF)만 있는 배치. 편집기가 개체를 만들 때의 설정으로 붙여 준다.
		/// </summary>
		private static bool IsSessionSettingBatch(string batch)
		{
			var tokens = Tokenize(batch);
			var i = 0;
			while (i < tokens.Count)
			{
				if (tokens[i].IsSymbol(";"))
				{
					i++;
					continue;
				}

				if (i + 2 < tokens.Count
					&& tokens[i].IsWord("SET")
					&& (tokens[i + 1].IsWord("ANSI_NULLS") || tokens[i + 1].IsWord("QUOTED_IDENTIFIER"))
					&& (tokens[i + 2].IsWord("ON") || tokens[i + 2].IsWord("OFF")))
				{
					i += 3;
					continue;
				}

				return false;
			}

			return tokens.Count > 0;
		}

		/// <summary>
		/// 확장 속성(설명 등) 프로시저 한 번만 부르는 배치. 문장이 더 이어지면 아니다.
		/// </summary>
		private static bool IsExtendedPropertyBatch(string batch)
		{
			var tokens = Tokenize(batch);
			if (tokens.Count < 2 || !(tokens[0].IsWord("EXEC") || tokens[0].IsWord("EXECUTE")))
			{
				return false;
			}

			var i = 1;
			if (tokens.Count > 3 && tokens[1].IsWord("sys") && tokens[2].IsSymbol("."))
			{
				i = 3;
			}

			if (!(tokens[i].IsWord("sp_addextendedproperty") || tokens[i].IsWord("sp_updateextendedproperty") || tokens[i].IsWord("sp_dropextendedproperty")))
			{
				return false;
			}

			for (i++; i < tokens.Count; i++)
			{
				var token = tokens[i];
				if (token.IsSymbol(";"))
				{
					return i == tokens.Count - 1;
				}

				if (token.Depth == 0 && token.Kind == TokenKind.Word && ForbiddenAfterTable.Contains(token.Text))
				{
					return false;
				}
			}

			return true;
		}

		/// <summary>
		/// SSMS처럼 줄에 GO만 있으면 배치를 나눈다. "GO 3"은 앞 배치를 세 번 실행한다.
		/// 문자열/주석/대괄호 이름 안의 GO는 무시한다. 빈 배치는 버린다.
		/// </summary>
		public static List<string> SplitBatches(string script)
		{
			var batches = new List<string>();
			if (string.IsNullOrEmpty(script))
			{
				return batches;
			}

			var batchStart = 0;
			var position = 0;
			var lineStart = true;

			while (position < script.Length)
			{
				if (lineStart)
				{
					var lineEnd = script.IndexOf('\n', position);
					var line = lineEnd < 0 ? script[position..] : script[position..lineEnd];
					var match = GoLineRegex().Match(line);
					if (match.Success)
					{
						var count = 1;
						if (match.Groups[1].Success && int.TryParse(match.Groups[1].Value, out var parsed) && parsed > 0)
						{
							count = parsed;
						}

						AddBatch(batches, script[batchStart..position], count);

						position = lineEnd < 0 ? script.Length : lineEnd + 1;
						batchStart = position;
						lineStart = true;
						continue;
					}
				}

				var c = script[position];
				lineStart = false;

				if (c == '\n')
				{
					lineStart = true;
					position++;
					continue;
				}

				if (c == '-' && position + 1 < script.Length && script[position + 1] == '-')
				{
					var lineEnd = script.IndexOf('\n', position);
					position = lineEnd < 0 ? script.Length : lineEnd;
					continue;
				}

				if (c == '/' && position + 1 < script.Length && script[position + 1] == '*')
				{
					position = SkipBlockComment(script, position);
					continue;
				}

				if (c == '\'' || c == '[' || c == '"')
				{
					position = SkipQuoted(script, position);
					continue;
				}

				position++;
			}

			AddBatch(batches, script[batchStart..], 1);
			return batches;
		}

		private static void AddBatch(List<string> batches, string batch, int count)
		{
			if (string.IsNullOrWhiteSpace(batch))
			{
				return;
			}

			for (int i = 0; i < count; i++)
			{
				batches.Add(batch);
			}
		}

		/// <summary>
		/// 주석만 공백으로 바꾼다. 문자열 리터럴과 대괄호 이름은 그대로 둔다(그 안의 --나 /*는 주석이 아니다).
		/// 예전 정규식 방식은 주석 안의 작은따옴표(-- don't)를 문자열 시작으로 읽어 주석을 제대로 지우지 못했다.
		/// </summary>
		public static string StripComments(string sql)
		{
			if (string.IsNullOrEmpty(sql))
			{
				return sql ?? string.Empty;
			}

			var builder = new StringBuilder(sql.Length);
			var position = 0;

			while (position < sql.Length)
			{
				var c = sql[position];

				if (c == '-' && position + 1 < sql.Length && sql[position + 1] == '-')
				{
					var lineEnd = sql.IndexOf('\n', position);
					position = lineEnd < 0 ? sql.Length : lineEnd;
					builder.Append(' ');
					continue;
				}

				if (c == '/' && position + 1 < sql.Length && sql[position + 1] == '*')
				{
					position = SkipBlockComment(sql, position);
					builder.Append(' ');
					continue;
				}

				if (c == '\'' || c == '[' || c == '"')
				{
					var end = SkipQuoted(sql, position);
					builder.Append(sql, position, end - position);
					position = end;
					continue;
				}

				builder.Append(c);
				position++;
			}

			return builder.ToString();
		}

		/// <summary>
		/// 줄 바꿈을 CRLF 하나로 통일한다. 이미 CRLF인 텍스트에 다시 적용해도 CR이 겹치지 않는다.
		/// </summary>
		public static string NormalizeNewLines(string text)
		{
			if (string.IsNullOrEmpty(text))
			{
				return text ?? string.Empty;
			}

			return text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
		}

		#region Editable Query
		private enum TokenKind
		{
			End,
			Word,
			QuotedName,
			String,
			Number,
			Symbol
		}

		/// <summary>
		/// 낱말/이름/문자열/숫자/기호 하나. Depth는 괄호 깊이(여는/닫는 괄호 자신은 바깥 깊이).
		/// </summary>
		private readonly record struct SqlToken(TokenKind Kind, string Text, int Depth)
		{
			public bool IsWord(string word) => Kind == TokenKind.Word && Text.Equals(word, StringComparison.OrdinalIgnoreCase);
			public bool IsSymbol(string symbol) => Kind == TokenKind.Symbol && Text == symbol;
		}

		/// <summary>
		/// FROM 테이블(과 별칭/힌트) 바로 뒤에 올 수 있는 절. 나머지(쉼표, JOIN, APPLY, UNION, PIVOT 등)는 결과가 테이블 하나에서 오지 않는다.
		/// </summary>
		private static readonly HashSet<string> ClausesAfterTable = new(StringComparer.OrdinalIgnoreCase) { "WHERE", "ORDER", "OPTION" };

		/// <summary>
		/// 컬럼 이름처럼 보이지만 값인 낱말. 결과 컬럼 이름이 없어 앱이 이름을 지어 붙인다.
		/// </summary>
		private static readonly HashSet<string> ValueKeywords = new(StringComparer.OrdinalIgnoreCase)
		{
			"NULL", "DEFAULT", "CURRENT_TIMESTAMP", "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER", "CASE", "NOT", "EXISTS"
		};

		/// <summary>
		/// 조회 뒤쪽(괄호 밖)에 나오면 다른 문장이 이어지거나 결과가 바뀌는 낱말. 저장 후 다시 조회할 때 같이 실행되면 안 된다.
		/// GROUP BY/HAVING은 결과 행이 테이블 행과 1:1이 아니다(ROLLUP 소계 행은 실제 키를 담고 있어 고치면 그 행이 바뀌었다).
		/// </summary>
		private static readonly HashSet<string> ForbiddenAfterTable = new(StringComparer.OrdinalIgnoreCase)
		{
			"UNION", "EXCEPT", "INTERSECT", "INTO", "FOR", "JOIN", "APPLY", "PIVOT", "UNPIVOT", "GROUP", "HAVING",
			"SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE", "EXEC", "EXECUTE", "DECLARE", "SET", "WITH",
			"IF", "WHILE", "BEGIN", "COMMIT", "ROLLBACK", "SAVE", "CREATE", "ALTER", "DROP", "GRANT", "REVOKE", "DENY",
			"USE", "DBCC", "KILL", "BACKUP", "RESTORE", "BULK", "WAITFOR", "PRINT", "RAISERROR", "RETURN", "GOTO",
			"OPEN", "CLOSE", "DEALLOCATE", "CHECKPOINT", "SHUTDOWN", "RECONFIGURE", "SETUSER", "REVERT",
			"READTEXT", "WRITETEXT", "UPDATETEXT"
		};

		/// <summary>
		/// 조회 결과를 그리드에서 고쳐 저장해도 되는 단순 조회면 그 테이블을 돌려준다.
		/// 허용: SELECT [ALL|DISTINCT] [TOP ...] 컬럼/별칭.컬럼/*/별칭.* FROM 테이블 [별칭] [힌트] [WHERE/GROUP BY/HAVING/ORDER BY/OPTION]
		/// 예전에는 쿼리 어디에서든 첫 FROM을 저장 대상으로 삼고 DB/서버 부분을 버려서, 다른 DB의 같은 이름 테이블이나
		/// 하위 쿼리/UNION/조인 결과를 고쳐 저장하면 이 탭 DB의 엉뚱한 행이 바뀌었다. 식이나 다른 이름(AS)으로 고른 컬럼도
		/// 이름만 맞으면 그 컬럼에 저장됐다(예: SELECT id + 1 AS id → 다른 행의 키로 수정/삭제).
		/// </summary>
		/// <param name="reason">저장할 수 없으면 그 이유</param>
		public static SqlTableReference? FindEditableTable(string query, out string reason)
		{
			reason = string.Empty;

			var batches = SplitBatches(query ?? string.Empty);
			if (batches.Count != 1)
			{
				reason = batches.Count == 0 ? "조회문이 없습니다." : "GO로 나뉜 여러 배치의 결과는 저장할 수 없습니다.";
				return null;
			}

			var tokens = Tokenize(batches[0]);
			SqlToken At(int index) => index < tokens.Count ? tokens[index] : default;

			if (!At(0).IsWord("SELECT"))
			{
				reason = "SELECT 문 하나로 된 조회 결과만 저장할 수 있습니다.";
				return null;
			}

			var i = 1;
			if (At(i).IsWord("ALL") || At(i).IsWord("DISTINCT"))
			{
				i++;
			}

			if (At(i).IsWord("TOP"))
			{
				i++;
				if (At(i).IsSymbol("("))
				{
					i = SkipGroup(tokens, i);
				}
				else if (At(i).Kind == TokenKind.Number)
				{
					i++;
				}
				else
				{
					reason = "TOP 구문을 읽지 못했습니다.";
					return null;
				}

				if (At(i).IsWord("PERCENT"))
				{
					i++;
				}
				if (At(i).IsWord("WITH") && At(i + 1).IsWord("TIES"))
				{
					i += 2;
				}
			}

			// 결과 컬럼 이름이 겹치면 앱이 이름을 지어 붙이므로(id_2) 같은 컬럼을 두 번 고르거나 *와 컬럼을 섞으면 저장하지 않는다.
			var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var itemCount = 0;
			var hasStar = false;
			while (true)
			{
				if (!TryReadSelectItem(tokens, ref i, out var column))
				{
					reason = "선택 목록에 식, 값, 하위 쿼리, 다른 이름(AS)이 있으면 저장할 수 없습니다. 컬럼 이름이나 *만 쓰세요.";
					return null;
				}

				itemCount++;
				hasStar |= column == null;
				if (column != null && !columns.Add(column))
				{
					reason = $"선택 목록에 '{column}'이(가) 두 번 있으면 저장할 수 없습니다.";
					return null;
				}

				if (!At(i).IsSymbol(","))
				{
					break;
				}
				i++;
			}

			if (hasStar && itemCount > 1)
			{
				reason = "선택 목록에 *와 다른 항목을 함께 쓰면 저장할 수 없습니다(같은 컬럼이 두 번 나올 수 있습니다).";
				return null;
			}

			if (!At(i).IsWord("FROM"))
			{
				reason = At(i).IsWord("INTO") ? "SELECT INTO 결과는 저장할 수 없습니다." : "FROM 테이블이 없는 조회 결과는 저장할 수 없습니다.";
				return null;
			}
			i++;

			var parts = ReadTableName(tokens, ref i);
			if (parts == null || parts.Count > 4)
			{
				reason = "FROM 대상이 테이블 이름이 아닙니다(하위 쿼리, 테이블 변수, 임시 테이블은 저장할 수 없습니다).";
				return null;
			}

			// 옛 형식 힌트 t (NOLOCK). 함수 호출 fn(1)도 여기서 넘어가지만, 테이블이 아니므로 호출부의 테이블 정보 조회에서 걸러진다.
			if (At(i).IsSymbol("("))
			{
				i = SkipGroup(tokens, i);
			}

			// 별칭
			if (At(i).IsWord("AS"))
			{
				i++;
				if (At(i).Kind is not (TokenKind.Word or TokenKind.QuotedName))
				{
					reason = "FROM 테이블의 별칭을 읽지 못했습니다.";
					return null;
				}
				i++;
			}
			else if (At(i).Kind == TokenKind.QuotedName
				|| (At(i).Kind == TokenKind.Word && !ClausesAfterTable.Contains(At(i).Text) && !ForbiddenAfterTable.Contains(At(i).Text) && !IsJoinWord(At(i).Text)))
			{
				i++;
			}

			// 힌트: 별칭 뒤의 옛 형식 (NOLOCK), WITH (NOLOCK)
			if (At(i).IsSymbol("("))
			{
				i = SkipGroup(tokens, i);
			}
			else if (At(i).IsWord("WITH") && At(i + 1).IsSymbol("("))
			{
				i = SkipGroup(tokens, i + 1);
			}

			var next = At(i);
			if (!(next.Kind == TokenKind.End || next.IsSymbol(";") || (next.Kind == TokenKind.Word && ClausesAfterTable.Contains(next.Text))))
			{
				reason = next.Kind == TokenKind.Word && ForbiddenAfterTable.Contains(next.Text) && !next.IsWord("JOIN") && !next.IsWord("APPLY")
					? $"'{next.Text}'이(가) 들어간 조회 결과는 저장할 수 없습니다. 테이블 하나를 조회하는 SELECT 문 하나만 쓰세요."
					: "FROM에 테이블이 하나만 있는 조회 결과만 저장할 수 있습니다(조인, APPLY, UNION, 쉼표로 나열한 테이블 등은 저장할 수 없습니다).";
				return null;
			}

			for (; i < tokens.Count; i++)
			{
				var token = tokens[i];
				if (token.Depth > 0)
				{
					continue;
				}

				if (token.IsSymbol(";"))
				{
					if (i + 1 < tokens.Count)
					{
						reason = "문장이 여러 개인 조회 결과는 저장할 수 없습니다.";
						return null;
					}
					break;
				}

				if (token.Kind == TokenKind.Word && ForbiddenAfterTable.Contains(token.Text))
				{
					reason = $"'{token.Text}'이(가) 들어간 조회 결과는 저장할 수 없습니다. 테이블 하나를 조회하는 SELECT 문 하나만 쓰세요.";
					return null;
				}
			}

			return new SqlTableReference(
				new SqlObjectName(parts.Count >= 2 ? parts[^2] : string.Empty, parts[^1]),
				parts.Count >= 3 ? parts[^3] : string.Empty,
				parts.Count >= 4 ? parts[^4] : string.Empty);
		}

		/// <summary>
		/// 선택 목록의 항목 하나. *, 별칭.*, [별칭.]컬럼 [[AS] 같은 이름]만 받는다.
		/// </summary>
		/// <param name="column">고른 컬럼 이름. *나 별칭.*이면 null.</param>
		private static bool TryReadSelectItem(List<SqlToken> tokens, ref int index, out string? column)
		{
			SqlToken At(int i) => i < tokens.Count ? tokens[i] : default;

			column = null;
			var position = index;
			if (At(position).IsSymbol("*"))
			{
				index = position + 1;
				return true;
			}

			var parts = 0;
			while (true)
			{
				var token = At(position);
				if (token.Kind == TokenKind.Word && !token.IsWord("FROM"))
				{
					// 변수(@x), 돈 값($5), NULL/CURRENT_TIMESTAMP 같은 값은 컬럼이 아니다.
					if (token.Text[0] is '@' or '$' || (parts == 0 && ValueKeywords.Contains(token.Text)))
					{
						return false;
					}
					column = token.Text;
				}
				else if (token.Kind == TokenKind.QuotedName)
				{
					column = Unquote(token.Text);
				}
				else if (token.IsSymbol("*") && column != null)
				{
					// 별칭.*
					column = null;
					index = position + 1;
					return true;
				}
				else
				{
					return false;
				}

				parts++;
				position++;
				if (!At(position).IsSymbol("."))
				{
					break;
				}
				position++;
			}

			string? alias = null;
			var next = At(position);
			if (next.IsWord("AS"))
			{
				position++;
				next = At(position);
				if (next.Kind is not (TokenKind.Word or TokenKind.QuotedName or TokenKind.String))
				{
					return false;
				}
				alias = Unquote(next.Text);
				position++;
			}
			else if (next.Kind is TokenKind.QuotedName or TokenKind.String || (next.Kind == TokenKind.Word && !next.IsWord("FROM") && !next.IsWord("INTO")))
			{
				alias = Unquote(next.Text);
				position++;
			}

			// 다른 이름으로 부르면 결과 컬럼이 실제 컬럼과 어긋난다.
			if (alias != null && !alias.Equals(column, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			// 뒤에 연산자나 괄호(함수 호출)가 오면 식이다.
			next = At(position);
			if (!(next.IsSymbol(",") || next.IsWord("FROM") || next.IsWord("INTO")))
			{
				return false;
			}

			index = position;
			return true;
		}

		private static bool IsJoinWord(string word)
		{
			return word.Equals("INNER", StringComparison.OrdinalIgnoreCase)
				|| word.Equals("LEFT", StringComparison.OrdinalIgnoreCase)
				|| word.Equals("RIGHT", StringComparison.OrdinalIgnoreCase)
				|| word.Equals("FULL", StringComparison.OrdinalIgnoreCase)
				|| word.Equals("CROSS", StringComparison.OrdinalIgnoreCase)
				|| word.Equals("OUTER", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// FROM 뒤의 테이블 이름 구간들(server.db.schema.name, db..name 형태 포함). 테이블 이름이 아니면 null.
		/// </summary>
		private static List<string>? ReadTableName(List<SqlToken> tokens, ref int index)
		{
			SqlToken At(int i) => i < tokens.Count ? tokens[i] : default;

			var parts = new List<string>();
			var position = index;
			while (true)
			{
				var token = At(position);
				string part;
				if (token.Kind == TokenKind.Word)
				{
					part = token.Text;
				}
				else if (token.Kind == TokenKind.QuotedName)
				{
					part = Unquote(token.Text);
				}
				else
				{
					return null;
				}

				parts.Add(part);
				position++;

				if (!At(position).IsSymbol("."))
				{
					break;
				}
				position++;

				// db..name처럼 비어 있는 구간
				while (At(position).IsSymbol("."))
				{
					parts.Add(string.Empty);
					position++;
				}
			}

			// 테이블 변수(@t)와 임시 테이블(#t)은 이 DB의 테이블이 아니다.
			var name = parts[^1];
			if (name.Length == 0 || name[0] is '@' or '#')
			{
				return null;
			}

			index = position;
			return parts;
		}

		/// <summary>
		/// 여는 괄호 위치에서 짝이 맞는 닫는 괄호 다음 위치.
		/// </summary>
		private static int SkipGroup(List<SqlToken> tokens, int index)
		{
			var depth = tokens[index].Depth;
			for (var i = index + 1; i < tokens.Count; i++)
			{
				if (tokens[i].Depth == depth && tokens[i].IsSymbol(")"))
				{
					return i + 1;
				}
			}

			return tokens.Count;
		}

		/// <summary>
		/// [이름], "이름", '문자열'의 따옴표를 벗긴다.
		/// </summary>
		private static string Unquote(string text)
		{
			if (text.Length >= 2)
			{
				var open = text[0];
				var close = open == '[' ? ']' : open;
				if (open is '[' or '"' or '\'' && text[^1] == close)
				{
					var closing = close.ToString();
					return text[1..^1].Replace(closing + closing, closing);
				}
			}

			return text;
		}

		/// <summary>
		/// 주석을 건너뛰고 낱말/이름/문자열/숫자/기호로 나눈다.
		/// </summary>
		private static List<SqlToken> Tokenize(string sql)
		{
			var tokens = new List<SqlToken>();
			var depth = 0;
			var position = 0;

			while (true)
			{
				position = SkipTrivia(sql, position);
				if (position >= sql.Length)
				{
					break;
				}

				var start = position;
				var c = sql[position];

				if (c == '\'')
				{
					position = SkipQuoted(sql, position);
					tokens.Add(new SqlToken(TokenKind.String, sql[start..position], depth));
				}
				else if (c == '[' || c == '"')
				{
					position = SkipQuoted(sql, position);
					tokens.Add(new SqlToken(TokenKind.QuotedName, sql[start..position], depth));
				}
				else if (char.IsDigit(c))
				{
					while (position < sql.Length && (char.IsLetterOrDigit(sql[position]) || sql[position] == '.'))
					{
						position++;
					}
					tokens.Add(new SqlToken(TokenKind.Number, sql[start..position], depth));
				}
				else if (IsWordChar(c))
				{
					ReadWord(sql, ref position);
					tokens.Add(new SqlToken(TokenKind.Word, sql[start..position], depth));
				}
				else
				{
					if (c == ')')
					{
						depth = Math.Max(0, depth - 1);
					}

					tokens.Add(new SqlToken(TokenKind.Symbol, c.ToString(), depth));

					if (c == '(')
					{
						depth++;
					}
					position++;
				}
			}

			return tokens;
		}
		#endregion

		/// <summary>
		/// 공백과 주석을 건너뛴 위치.
		/// </summary>
		public static int SkipTrivia(string sql, int position)
		{
			while (position < sql.Length)
			{
				var c = sql[position];
				if (char.IsWhiteSpace(c))
				{
					position++;
					continue;
				}

				if (c == '-' && position + 1 < sql.Length && sql[position + 1] == '-')
				{
					var lineEnd = sql.IndexOf('\n', position);
					position = lineEnd < 0 ? sql.Length : lineEnd + 1;
					continue;
				}

				if (c == '/' && position + 1 < sql.Length && sql[position + 1] == '*')
				{
					position = SkipBlockComment(sql, position);
					continue;
				}

				break;
			}

			return position;
		}

		/// <summary>
		/// T-SQL 블록 주석은 중첩될 수 있다.
		/// </summary>
		private static int SkipBlockComment(string sql, int position)
		{
			var depth = 0;
			while (position < sql.Length)
			{
				if (sql[position] == '/' && position + 1 < sql.Length && sql[position + 1] == '*')
				{
					depth++;
					position += 2;
					continue;
				}

				if (sql[position] == '*' && position + 1 < sql.Length && sql[position + 1] == '/')
				{
					depth--;
					position += 2;
					if (depth == 0)
					{
						return position;
					}
					continue;
				}

				position++;
			}

			return sql.Length;
		}

		/// <summary>
		/// '문자열', [이름], "이름"을 건너뛴다. 닫는 문자를 두 번 쓰면 이스케이프다.
		/// </summary>
		private static int SkipQuoted(string sql, int position)
		{
			var close = sql[position] switch
			{
				'[' => ']',
				'"' => '"',
				_ => '\''
			};

			position++;
			while (position < sql.Length)
			{
				if (sql[position] == close)
				{
					if (position + 1 < sql.Length && sql[position + 1] == close)
					{
						position += 2;
						continue;
					}

					return position + 1;
				}

				position++;
			}

			return sql.Length;
		}

		private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';

		private static string ReadWord(string sql, ref int position)
		{
			var start = position;
			while (position < sql.Length && IsWordChar(sql[position]))
			{
				position++;
			}
			return sql[start..position];
		}

		/// <summary>
		/// a.b, [a].[b], "a".b 같은 이름의 끝 위치. 이름이 없으면 시작 위치 그대로.
		/// </summary>
		private static int ReadMultipartName(string sql, int position)
		{
			var end = position;
			while (true)
			{
				if (end >= sql.Length)
				{
					return end;
				}

				var c = sql[end];
				int partEnd;
				if (c == '[' || c == '"')
				{
					partEnd = SkipQuoted(sql, end);
				}
				else if (IsWordChar(c))
				{
					partEnd = end;
					ReadWord(sql, ref partEnd);
				}
				else
				{
					return end;
				}

				end = partEnd;

				// 다음 구간이 있는지 본다. 점 앞뒤 공백과 db..name처럼 비어 있는 구간은 허용한다.
				var probe = end;
				var hasDot = false;
				while (probe < sql.Length && (sql[probe] == ' ' || sql[probe] == '\t' || sql[probe] == '.'))
				{
					hasDot |= sql[probe] == '.';
					probe++;
				}

				if (hasDot && probe < sql.Length && (sql[probe] == '[' || sql[probe] == '"' || IsWordChar(sql[probe])))
				{
					end = probe;
					continue;
				}

				return end;
			}
		}

		[GeneratedRegex(@"^\s*go(?:\s+(\d+))?\s*(?:--.*)?\r?$", RegexOptions.IgnoreCase)]
		private static partial Regex GoLineRegex();
	}
}
