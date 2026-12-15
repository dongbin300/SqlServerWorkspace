using System.Text;

namespace SqlServerWorkspace.DataModels
{
	/// <summary>
	/// 트리 노드 경로({connectionId}/{database}/{Table|View|Function|Procedure}/{objectName}/...)를 만들고 해석한다.
	/// 각 구간은 이스케이프해서 붙이므로 이름에 '/'가 들어 있어도 구간이 어긋나지 않는다.
	/// 예전에는 문자열을 그대로 이어 붙여, DB나 객체 이름에 '/'가 있으면 DB 이름/부모 경로를 잘못 읽었다.
	/// </summary>
	public static class TreePath
	{
		public const char Separator = '/';

		public const string TableTitle = "Table";
		public const string ViewTitle = "View";
		public const string FunctionTitle = "Function";
		public const string ProcedureTitle = "Procedure";

		/// <summary>
		/// 구간 하나를 경로에 넣을 수 있게 만든다. '%'와 '/'만 바꾼다.
		/// </summary>
		public static string Escape(string segment)
		{
			if (segment.IndexOfAny(['%', Separator]) < 0)
			{
				return segment;
			}

			return segment.Replace("%", "%25").Replace("/", "%2F");
		}

		public static string Unescape(string segment)
		{
			if (!segment.Contains('%'))
			{
				return segment;
			}

			var builder = new StringBuilder(segment.Length);
			for (int i = 0; i < segment.Length; i++)
			{
				if (segment[i] == '%' && i + 2 < segment.Length && TryDecode(segment[i + 1], segment[i + 2], out var decoded))
				{
					builder.Append(decoded);
					i += 2;
					continue;
				}

				builder.Append(segment[i]);
			}

			return builder.ToString();
		}

		private static bool TryDecode(char high, char low, out char decoded)
		{
			decoded = default;

			if (high == '2' && low == '5')
			{
				decoded = '%';
				return true;
			}

			if (high == '2' && (low == 'F' || low == 'f'))
			{
				decoded = '/';
				return true;
			}

			return false;
		}

		/// <summary>
		/// 연결 노드(최상위)의 경로.
		/// </summary>
		public static string Root(string connectionId) => Escape(connectionId);

		/// <summary>
		/// 부모 경로 뒤에 구간 하나를 붙인다. 구간은 이스케이프된다.
		/// </summary>
		public static string Combine(string parentPath, string segment)
		{
			return string.IsNullOrEmpty(parentPath) ? Escape(segment) : $"{parentPath}{Separator}{Escape(segment)}";
		}

		public static string Combine(string parentPath, params string[] segments)
		{
			var path = parentPath;
			foreach (var segment in segments)
			{
				path = Combine(path, segment);
			}
			return path;
		}

		/// <summary>
		/// 경로를 원래 이름 구간들로 나눈다.
		/// </summary>
		public static string[] GetSegments(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return [];
			}

			return path.Split(Separator).Select(Unescape).ToArray();
		}

		public static string GetConnectionId(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return string.Empty;
			}

			var index = path.IndexOf(Separator);
			return Unescape(index < 0 ? path : path[..index]);
		}

		/// <summary>
		/// 연결 바로 아래 구간(데이터베이스 이름). 서버 노드면 빈 문자열.
		/// </summary>
		public static string GetDatabaseName(string path)
		{
			var segments = path.Split(Separator);
			return segments.Length < 2 ? string.Empty : Unescape(segments[1]);
		}

		public static string GetParent(string path)
		{
			var index = path.LastIndexOf(Separator);
			return index < 0 ? string.Empty : path[..index];
		}

		/// <summary>
		/// 마지막 구간의 원래 이름.
		/// </summary>
		public static string GetLeafName(string path)
		{
			var index = path.LastIndexOf(Separator);
			return Unescape(index < 0 ? path : path[(index + 1)..]);
		}

		public static string ForDatabase(string connectionId, string database)
		{
			return Combine(Root(connectionId), database);
		}

		/// <summary>
		/// 객체 종류별 타이틀 노드 경로. 예) {id}/{db}/Procedure
		/// </summary>
		public static string ForTitle(string connectionId, string database, string title)
		{
			return Combine(ForDatabase(connectionId, database), title);
		}

		public static string ForObject(string connectionId, string database, string title, string objectName)
		{
			return Combine(ForTitle(connectionId, database, title), objectName);
		}
	}
}
