// 拖放暂存的语义层（矩阵 C5/C4 / S4-2）：决定一次拖放该做 stage / unstage / 拒绝。
// UITK 无内建 DnD（2022.3 无 PointerMoveEvent 之外的 drag 通道），故本类只做
// 纯函数决策，拖拽状态机由 GitWindow 用 PointerDown/Move/Up 自己搭。
using System.Collections.Generic;

namespace KF.GitUI
{
    /// <summary>Commit 页的可拖放分区。</summary>
    public enum CommitDropZone
    {
        /// <summary>未暂存分区（拖进来 = stage）。</summary>
        Changes,
        /// <summary>已暂存分区（拖进来 = unstage）。</summary>
        Staged,
        /// <summary>其它分区（冲突/未跟踪/已忽略）不参与拖放。</summary>
        Other,
    }

    /// <summary>一次拖放的意图。</summary>
    public enum DropIntent
    {
        /// <summary>把条目 stage（未暂存 → 已暂存）。</summary>
        Stage,
        /// <summary>把条目 unstage（已暂存 → 未暂存）。</summary>
        Unstage,
        /// <summary>同区内或不可拖放分区——拒绝。</summary>
        Reject,
    }

    public static class CommitDragDrop
    {
        /// <summary>
        /// 由「来源分区」与「落点分区」判定意图（纯函数）。
        /// 规则：未暂存↔已暂存 才有效；同区/涉及 Other 一律拒绝（不做无意义拖放）。
        /// </summary>
        public static DropIntent Resolve(CommitDropZone from, CommitDropZone to)
        {
            if (from == CommitDropZone.Changes && to == CommitDropZone.Staged) return DropIntent.Stage;
            if (from == CommitDropZone.Staged && to == CommitDropZone.Changes) return DropIntent.Unstage;
            return DropIntent.Reject;
        }

        /// <summary>该分区是否可作为拖放源（未跟踪/已忽略/冲突不参与——它们没有对应操作）。</summary>
        public static bool IsDraggableSource(CommitDropZone zone)
        {
            return zone == CommitDropZone.Changes || zone == CommitDropZone.Staged;
        }

        /// <summary>该分区是否可作为落点。</summary>
        public static bool IsDropTarget(CommitDropZone zone)
        {
            return zone == CommitDropZone.Changes || zone == CommitDropZone.Staged;
        }

        /// <summary>
        /// 从一组 ChangeItem 里取可拖放的路径集合（目录=递归子树，调用方已展开）。
        /// 返回去重后的有序路径列表；空 = 无可拖内容。
        /// </summary>
        public static List<string> CollectPaths(IEnumerable<ChangeItem> items)
        {
            var seen = new SortedSet<string>();
            var result = new List<string>();
            if (items == null) return result;
            foreach (var it in items)
            {
                if (it == null || string.IsNullOrEmpty(it.Path)) continue;
                if (seen.Add(it.Path)) result.Add(it.Path);
            }
            return result;
        }
    }
}
