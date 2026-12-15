using System.Data;

namespace SqlServerWorkspace.Data
{
	public class TableColumnInfo
	{
		public TableColumnInfo(string name, string type, string length, bool isNotNull)
		{
			Name = name;
			Type = type;
			Length = length;
			IsNotNull = isNotNull;
		}

		public TableColumnInfo(string name, string typeString, bool isKey, bool isNotNull, string description)
		{
			Name = name;
			Type = string.Empty;
			Length = string.Empty;
			TypeString = typeString;
			IsKey = isKey;
			IsNotNull = isNotNull;
			Description = description;
		}

		public string Name { get; set; }
		public string Type { get; set; }

		/// <summary>
		/// SqlDbType에 이름이 없는 형식(geography, hierarchyid, sql_variant 등)도 예외 없이 대응시킨다.
		/// 예전에는 Enum.Parse가 예외를 던져 그런 컬럼이 하나라도 있는 테이블은 열리지도 저장되지도 않았다.
		/// </summary>
		public SqlDbType TrueType => MapType(Type);

		/// <summary>
		/// 문자형은 CHARACTER_MAXIMUM_LENGTH(-1은 max), 숫자형은 "정밀도,소수 자릿수" 형식.
		/// </summary>
		public string Length { get; set; }
		public bool IsKey { get; set; } = false;
		public bool IsNotNull { get; set; } = false;
		public bool IsIdentity { get; set; } = false;
		public bool IsComputed { get; set; } = false;
		public int? DateTimePrecision { get; set; }
		public string Description { get; set; } = string.Empty;

		/// <summary>
		/// Only For New Table
		/// </summary>
		public string TypeString { get; set; } = string.Empty;

		public bool IsRowVersion => Type.Equals("timestamp", StringComparison.OrdinalIgnoreCase) || Type.Equals("rowversion", StringComparison.OrdinalIgnoreCase);

		/// <summary>
		/// CLR 사용자 정의 형식. 클라이언트에 형식 어셈블리가 없으므로 바이트로만 읽고 저장하지 않는다.
		/// </summary>
		public bool IsUserDefinedType => TrueType == SqlDbType.Udt;

		/// <summary>
		/// INSERT/UPDATE에 값을 넣을 수 있는 컬럼인지. Identity, 계산 컬럼, rowversion, UDT는 서버가 정하거나 다룰 수 없다.
		/// </summary>
		public bool IsWritable => !IsIdentity && !IsComputed && !IsRowVersion && !IsUserDefinedType;

		public static SqlDbType MapType(string type)
		{
			var normalized = (type ?? string.Empty).Trim().ToLowerInvariant();

			return normalized switch
			{
				"numeric" => SqlDbType.Decimal,
				"rowversion" => SqlDbType.Timestamp,
				"sql_variant" => SqlDbType.Variant,
				"sysname" => SqlDbType.NVarChar,
				"geography" or "geometry" or "hierarchyid" => SqlDbType.Udt,
				"" => SqlDbType.Variant,
				_ => Enum.TryParse<SqlDbType>(normalized, true, out var parsed) && !int.TryParse(normalized, out _) ? parsed : SqlDbType.Udt
			};
		}

		/// <summary>
		/// DDL에 그대로 쓸 수 있는 형식 문자열.
		/// 예전에는 smallint(5,0), float(53,), money(19,4), varchar(-1)처럼 실행할 수 없는 문자열을 만들었다.
		/// </summary>
		public string ToTypeString()
		{
			var type = Type.ToLowerInvariant();

			switch (type)
			{
				case "char":
				case "varchar":
				case "nchar":
				case "nvarchar":
				case "binary":
				case "varbinary":
					if (string.IsNullOrEmpty(Length))
					{
						return Type;
					}
					return Length == "-1" ? $"{Type}(max)" : $"{Type}({Length})";

				case "decimal":
				case "numeric":
					return string.IsNullOrEmpty(Length) || !Length.Contains(',') ? Type : $"{Type}({Length})";

				case "datetime2":
				case "time":
				case "datetimeoffset":
					return DateTimePrecision is int precision && precision != 7 ? $"{Type}({precision})" : Type;

				default:
					return Type;
			}
		}
	}
}
