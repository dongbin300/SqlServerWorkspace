using SqlServerWorkspace.DataModels;

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace SqlServerWorkspace.Views.CustomControls
{
	/// <summary>
	/// 아직 자식을 읽지 않은 지연 노드도 "펼칠 수 있는 항목"으로 UI 자동화(화면 낭독기 등)에 알리는 트리뷰.
	/// WPF 기본 TreeViewItem은 자식이 없으면(HasItems=false) 잎(LeafNode)으로 보고하고 Expand를 거부해서,
	/// 화면 낭독기로는 읽기 전 목록을 펼 수 없었다.
	/// </summary>
	public class LazyTreeView : TreeView
	{
		protected override DependencyObject GetContainerForItemOverride() => new LazyTreeViewItem();

		protected override bool IsItemItsOwnContainerOverride(object item) => item is LazyTreeViewItem;
	}

	public class LazyTreeViewItem : TreeViewItem
	{
		protected override DependencyObject GetContainerForItemOverride() => new LazyTreeViewItem();

		protected override bool IsItemItsOwnContainerOverride(object item) => item is LazyTreeViewItem;

		protected override AutomationPeer OnCreateAutomationPeer() => new LazyTreeViewItemAutomationPeer(this);
	}

	/// <summary>
	/// 펼침 상태를 노드의 CanExpand 기준으로 알린다. 노드가 아니면 기본 동작을 따른다.
	/// </summary>
	public sealed class LazyTreeViewItemAutomationPeer(LazyTreeViewItem owner) : TreeViewItemAutomationPeer(owner), IExpandCollapseProvider
	{
		private TreeNode? Node => owner.DataContext as TreeNode;

		ExpandCollapseState IExpandCollapseProvider.ExpandCollapseState
		{
			get
			{
				if (Node is not TreeNode node)
				{
					return owner.HasItems ? (owner.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed) : ExpandCollapseState.LeafNode;
				}

				if (!node.CanExpand)
				{
					return ExpandCollapseState.LeafNode;
				}

				return owner.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
			}
		}

		void IExpandCollapseProvider.Expand()
		{
			if (!IsEnabled())
			{
				throw new ElementNotEnabledException();
			}

			var canExpand = Node?.CanExpand ?? owner.HasItems;
			if (!canExpand)
			{
				throw new InvalidOperationException();
			}

			// IsExpanded가 바뀌면 트리의 Expanded 이벤트에서 자식을 읽는다.
			owner.IsExpanded = true;
		}

		void IExpandCollapseProvider.Collapse()
		{
			if (!IsEnabled())
			{
				throw new ElementNotEnabledException();
			}

			owner.IsExpanded = false;
		}
	}
}
