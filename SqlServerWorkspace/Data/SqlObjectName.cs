using System.Text;

namespace SqlServerWorkspace.Data
{
	/// <summary>
	/// 스키마를 포함한 객체 이름.
	/// 트리와 탭에는 dbo 객체를 예전처럼 이름만(usp_x), 다른 스키마는 schema.name(sales.usp_x)으로 표시한다.
	/// 이름에 '.'이나 대괄호가 있으면 [a.b]처럼 감싸 표시해서 표시 이름을 다시 읽어도 뜻이 바뀌지 않게 한다.
	/// </summary>
	public readonly record struct SqlObjectName(string Schema, string Name)
	{
		public const string DefaultSchema = "dbo";

		/// <summary>
		/// 표시용 이름. dbo는 생략한다.
		/// </summary>
		public string DisplayName => string.IsNullOrEmpty(Schema) || Schema.Equals(DefaultSchema, StringComparison.OrdinalIgnoreCase)
			? FormatPart(Name)
			: $"{FormatPart(Schema)}.{FormatPart(Name)}";

		/// <summary>
		/// SQL에 그대로 넣을 수 있게 대괄호로 감싼 이름. 스키마를 모르면 이름만 감싼다(서버의 기본 스키마 규칙을 따른다).
		/// </summary>
		public string Quoted => string.IsNullOrEmpty(Schema) ? Quote(Name) : $"{Quote(Schema)}.{Quote(Name)}";

		/// <summary>
		/// 스키마가 비어 있으면 dbo로 채운 이름.
		/// </summary>
		public SqlObjectName WithDefaultSchema() => string.IsNullOrEmpty(Schema) ? this with { Schema = DefaultSchema } : this;

		public override string ToString() => DisplayName;

		/// <summary>
		/// 트리/탭에 표시된 이름을 해석한다. 스키마가 없으면 dbo로 본다(표시 규칙상 dbo만 생략되므로).
		/// </summary>
		public static SqlObjectName FromDisplayName(string displayName)
		{
			return Parse(displayName).WithDefaultSchema();
		}

		/// <summary>
		/// 사용자가 입력한 T-SQL 다중 부분 이름을 해석한다. server.db.schema.name 중 마지막 두 부분만 쓴다.
		/// 스키마가 없으면 비워 둔다.
		/// </summary>
		public static SqlObjectName Parse(string text)
		{
			var parts = SplitParts(text ?? string.Empty);

			return parts.Count switch
			{
				0 => new SqlObjectName(string.Empty, string.Empty),
				1 => new SqlObjectName(string.Empty, parts[0]),
				_ => new SqlObjectName(parts[^2], parts[^1])
			};
		}

		/// <summary>
		/// [a].[b], "a"."b", a.b 형태를 구간별로 나눈다. 구간 사이 공백은 허용한다.
		/// </summary>
		public static List<string> SplitParts(string text)
		{
			var parts = new List<string>();
			var builder = new StringBuilder();
			var i = 0;
			var hasPart = false;
			var isQuoted = false;

			// 감싼 구간([ a ])은 공백까지 이름이므로 다듬지 않는다. 감싸지 않은 구간만 앞뒤 공백을 버린다.
			string FinishPart()
			{
				var part = !hasPart ? string.Empty : isQuoted ? builder.ToString() : builder.ToString().Trim();
				builder.Clear();
				hasPart = false;
				isQuoted = false;
				return part;
			}

			while (i < text.Length)
			{
				var c = text[i];

				if (c == '[' || c == '"')
				{
					var close = c == '[' ? ']' : '"';
					i++;
					while (i < text.Length)
					{
						if (text[i] == close)
						{
							// ]]나 ""는 닫는 문자 자체를 뜻한다.
							if (i + 1 < text.Length && text[i + 1] == close)
							{
								builder.Append(close);
								i += 2;
								continue;
							}

							i++;
							break;
						}

						builder.Append(text[i]);
						i++;
					}

					hasPart = true;
					isQuoted = true;
					continue;
				}

				if (c == '.')
				{
					parts.Add(FinishPart());
					i++;
					continue;
				}

				if (char.IsWhiteSpace(c) && (!hasPart || isQuoted))
				{
					i++;
					continue;
				}

				builder.Append(c);
				hasPart = true;
				i++;
			}

			if (hasPart)
			{
				parts.Add(FinishPart());
			}

			return parts;
		}

		/// <summary>
		/// QUOTENAME과 같은 규칙으로 감싼다.
		/// </summary>
		public static string Quote(string part)
		{
			return $"[{part.Replace("]", "]]")}]";
		}

		/// <summary>
		/// 표시할 때 감쌀 필요가 있는 이름만 감싼다. 대부분의 이름은 그대로 보인다.
		/// </summary>
		private static string FormatPart(string part)
		{
			var needsQuote = part.Length == 0
				|| part.IndexOfAny(['.', '[', ']', '"']) >= 0
				|| char.IsWhiteSpace(part[0])
				|| char.IsWhiteSpace(part[^1]);

			return needsQuote ? Quote(part) : part;
		}

		public static string Display(string schema, string name) => new SqlObjectName(schema, name).DisplayName;
	}
}
