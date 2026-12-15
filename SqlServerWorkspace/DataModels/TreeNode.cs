using SqlServerWorkspace.Enums;

namespace SqlServerWorkspace.DataModels
{
	using System.Collections.Concurrent;
	using System.Collections.ObjectModel;
	using System.Collections.Specialized;
	using System.ComponentModel;
	using System.Runtime.CompilerServices;
	using System.Windows.Media;

	/// <summary>
	/// 트리/목록 아이콘의 도형과 색. 노드 수만큼 만들지 않고 문자열마다 한 번만 만들어 얼려 둔다(얼린 객체는 스레드 간에도 공유된다).
	/// </summary>
	public static class IconCache
	{
		private static readonly ConcurrentDictionary<string, Geometry> geometries = new(StringComparer.Ordinal);
		private static readonly ConcurrentDictionary<string, Brush> brushes = new(StringComparer.OrdinalIgnoreCase);

		public static Geometry? GetGeometry(string data)
		{
			if (string.IsNullOrEmpty(data))
			{
				return null;
			}

			return geometries.GetOrAdd(data, static value =>
			{
				var geometry = Geometry.Parse(value);
				geometry.Freeze();
				return geometry;
			});
		}

		public static Brush? GetBrush(string color)
		{
			if (string.IsNullOrEmpty(color))
			{
				return null;
			}

			return brushes.GetOrAdd(color, static value =>
			{
				var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
				brush.Freeze();
				return brush;
			});
		}
	}

	public class TreeNode : INotifyPropertyChanged
	{
		private string _name;
		private TreeNodeType _type;
		private string _path;
		private string _svgData;
		private string _svgColor;
		private ObservableCollection<TreeNode> _children = [];
		private bool _isExpanded;
		private bool _isVisible = true;
		private bool _isSelected;
		private bool _isLoaded;
		private bool _isLoading;

		public TreeNode(string name, TreeNodeType type, string path, string? svgData = null, string? svgColor = null, bool isExpanded = false)
		{
			_name = name;
			_type = type;
			_path = path;
			_svgData = svgData ?? string.Empty;
			_svgColor = svgColor ?? string.Empty;
			_isExpanded = isExpanded;
			_children.CollectionChanged += Children_CollectionChanged;
		}

		public string Name
		{
			get => _name;
			set => SetField(ref _name, value);
		}

		public TreeNodeType Type
		{
			get => _type;
			set
			{
				if (SetField(ref _type, value))
				{
					OnPropertyChanged(nameof(CanExpand));
				}
			}
		}

		/// <summary>
		/// 자식 목록. 많은 노드를 한꺼번에 넣을 때는 하나씩 Add하지 말고 컬렉션을 통째로 바꾼다.
		/// Add마다 트리뷰가 컨테이너를 갱신해 수천 개짜리 목록에서 눈에 띄게 느렸다.
		/// </summary>
		public ObservableCollection<TreeNode> Children
		{
			get => _children;
			set
			{
				if (_children == value)
				{
					return;
				}

				_children.CollectionChanged -= Children_CollectionChanged;
				_children = value ?? [];
				_children.CollectionChanged += Children_CollectionChanged;
				OnPropertyChanged();
				OnPropertyChanged(nameof(CanExpand));
			}
		}

		public string Path
		{
			get => _path;
			set => SetField(ref _path, value);
		}

		public string SvgData
		{
			get => _svgData;
			set
			{
				if (SetField(ref _svgData, value))
				{
					OnPropertyChanged(nameof(IconGeometry));
				}
			}
		}

		public string SvgColor
		{
			get => _svgColor;
			set
			{
				if (SetField(ref _svgColor, value))
				{
					OnPropertyChanged(nameof(IconBrush));
				}
			}
		}

		/// <summary>
		/// 아이콘 도형. 같은 문자열은 한 번만 해석해 얼린(Freeze) 객체를 같이 쓴다.
		/// 예전에는 Path.Data에 문자열을 바인딩해, 스크롤로 항목 컨테이너가 재사용될 때마다 수백 글자짜리 경로를 다시 해석했다.
		/// </summary>
		public Geometry? IconGeometry => IconCache.GetGeometry(_svgData);

		public Brush? IconBrush => IconCache.GetBrush(_svgColor);

		public bool IsExpanded
		{
			get => _isExpanded;
			set => SetField(ref _isExpanded, value);
		}

		/// <summary>
		/// 이름 옆에 흐리게 붙는 보조 표시(목록 노드의 개체 수 등). 비어 있으면 숨긴다.
		/// </summary>
		public string Badge
		{
			get => _badge;
			set => SetField(ref _badge, value ?? string.Empty);
		}
		private string _badge = string.Empty;

		/// <summary>
		/// 트리뷰 선택 상태와 양방향으로 묶인다. 이름변경/복제 후 새 노드를 코드에서 선택할 때 쓴다.
		/// </summary>
		public bool IsSelected
		{
			get => _isSelected;
			set => SetField(ref _isSelected, value);
		}

		/// <summary>
		/// 키워드 필터 결과. 트리를 복제하지 않고 이 값으로 표시 여부만 바꾼다.
		/// 복제 방식은 클릭한 노드가 복제본이라 자식을 추가해도 다음 갱신 때 버려지는 문제가 있었다.
		/// </summary>
		public bool IsVisible
		{
			get => _isVisible;
			set => SetField(ref _isVisible, value);
		}

		/// <summary>
		/// 자식을 서버에서 읽어 채웠는지. 예전에는 자식 개수로만 판단해서
		/// 비어 있는 목록(예: 뷰가 없는 DB)은 클릭할 때마다 다시 조회했다.
		/// </summary>
		public bool IsLoaded
		{
			get => _isLoaded;
			set
			{
				if (SetField(ref _isLoaded, value))
				{
					OnPropertyChanged(nameof(CanExpand));
				}
			}
		}

		/// <summary>
		/// 자식을 읽는 중. 같은 노드를 연달아 눌러도 조회가 겹치지 않게 막고, 트리에 진행 표시를 띄운다.
		/// </summary>
		public bool IsLoading
		{
			get => _isLoading;
			set => SetField(ref _isLoading, value);
		}

		/// <summary>
		/// 펼쳤을 때 서버에서 자식을 읽어 오는 노드인지.
		/// </summary>
		public bool IsLazy => Type is TreeNodeType.ServerNode
			or TreeNodeType.DatabaseNode
			or TreeNodeType.TableTitleNode
			or TreeNodeType.ViewTitleNode
			or TreeNodeType.FunctionTitleNode
			or TreeNodeType.ProcedureTitleNode
			or TreeNodeType.ProcedureNode;

		/// <summary>
		/// 펼침 화살표를 보여줄지. 아직 읽지 않은 노드도 펼칠 수 있다는 것을 보여준다.
		/// 예전에는 자식이 있어야만 화살표가 보여, 펼칠 수 있는 노드인지 알 수 없었다.
		/// </summary>
		public bool CanExpand => _children.Count > 0 || (IsLazy && !IsLoaded);

		public bool IsStructureNode => Type is TreeNodeType.ServerNode
			or TreeNodeType.DatabaseNode
			or TreeNodeType.TableTitleNode
			or TreeNodeType.ViewTitleNode
			or TreeNodeType.FunctionTitleNode
			or TreeNodeType.ProcedureTitleNode;

		public bool IsTitleNode => Type is TreeNodeType.TableTitleNode
			or TreeNodeType.ViewTitleNode
			or TreeNodeType.FunctionTitleNode
			or TreeNodeType.ProcedureTitleNode;

		public bool IsObjectNode => Type is TreeNodeType.TableNode
			or TreeNodeType.ViewNode
			or TreeNodeType.FunctionNode
			or TreeNodeType.ProcedureNode;

		/// <summary>
		/// 목록(Quick Open 등)에 보일 개체 종류.
		/// </summary>
		public string KindLabel => Type switch
		{
			TreeNodeType.TableNode => TreePath.TableTitle,
			TreeNodeType.ViewNode => TreePath.ViewTitle,
			TreeNodeType.FunctionNode => TreePath.FunctionTitle,
			TreeNodeType.ProcedureNode => TreePath.ProcedureTitle,
			_ => string.Empty
		};

		/// <summary>
		/// 경로 첫 구간(연결 Id).
		/// </summary>
		public string ConnectionId => TreePath.GetConnectionId(Path);

		public event PropertyChangedEventHandler? PropertyChanged;

		protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
		}

		private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
		{
			if (EqualityComparer<T>.Default.Equals(field, value))
			{
				return false;
			}

			field = value;
			OnPropertyChanged(propertyName);
			return true;
		}

		private void Children_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
		{
			OnPropertyChanged(nameof(CanExpand));
		}

		public string GetParentName()
		{
			var parentPath = ParentPath;
			return string.IsNullOrEmpty(parentPath) ? string.Empty : TreePath.GetLeafName(parentPath);
		}

		/// <summary>
		/// 부모 노드의 경로. 시각 트리를 거슬러 올라가지 않고 부모를 찾기 위해 쓴다.
		/// </summary>
		public string ParentPath => TreePath.GetParent(Path);

		public string GetDatabaseName() => TreePath.GetDatabaseName(Path);

		/// <summary>
		/// 키워드에 맞춰 이 노드와 하위 노드의 표시 여부를 제자리에서 갱신하고, 표시 여부를 반환한다.
		/// 키워드가 없으면 전부 표시한다.
		/// </summary>
		/// <param name="keywords">";"로 구분해 입력한 다중 키워드</param>
		/// <param name="isParentMatchedProcedure">부모가 키워드에 걸린 프로시저인지 여부. 참조 항목을 같이 보여주기 위함</param>
		public bool ApplyFilter(IReadOnlyList<string> keywords, bool isParentMatchedProcedure = false)
		{
			if (keywords.Count == 0)
			{
				IsVisible = true;
				foreach (var child in Children)
				{
					child.ApplyFilter(keywords);
				}
				return true;
			}

			var isMatched = IsObjectNode && MatchesKeyword(keywords);

			// 프로시저가 키워드에 걸리면 그 아래 참조 항목도 같이 보여준다.
			var isMatchedProcedure = (isMatched || isParentMatchedProcedure) && Type == TreeNodeType.ProcedureNode;

			var isAnyChildVisible = false;
			foreach (var child in Children)
			{
				isAnyChildVisible |= child.ApplyFilter(keywords, isMatchedProcedure);
			}

			// 서버/DB/타이틀 노드는 골격이므로 항상 남긴다.
			IsVisible = IsStructureNode || isMatched || isParentMatchedProcedure || isAnyChildVisible;

			return IsVisible;
		}

		private bool MatchesKeyword(IReadOnlyList<string> keywords)
		{
			for (int i = 0; i < keywords.Count; i++)
			{
				if (Name.Contains(keywords[i], StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}

			return false;
		}
	}
}
