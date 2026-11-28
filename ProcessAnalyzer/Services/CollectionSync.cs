using System.Collections.ObjectModel;

namespace ProcessAnalyzer.Services;

/// <summary>
/// 可观察集合的"最小差异合并"工具。
/// 刷新时通过移除 / 就更新 / 插入 / 移动（而不是 Clear + AddRange）来同步列表，
/// 从而避免 DataGrid 选中项丢失、滚动条跳动与界面闪烁。
/// </summary>
public static class CollectionSync
{
    /// <summary>
    /// 把 <paramref name="target"/> 同步为 <paramref name="desired"/> 的内容与顺序。
    /// </summary>
    /// <param name="keySelector">元素的唯一键（PID / TID / 模块名+基址）。</param>
    /// <param name="apply">对已存在的同键元素就地写入新值（可传 <c>null</c> 表示直接替换对象）。</param>
    public static void Sync<T, TKey>(
        ObservableCollection<T> target,
        IReadOnlyList<T> desired,
        Func<T, TKey> keySelector,
        Action<T, T>? apply = null)
        where TKey : notnull
    {
        if (target.Count == 0)
        {
            foreach (T item in desired)
            {
                target.Add(item);
            }

            return;
        }

        var desiredByKey = new Dictionary<TKey, T>(desired.Count);
        foreach (T item in desired)
        {
            desiredByKey[keySelector(item)] = item;
        }

        // 1) 删除已经消失的元素（倒序删除，索引稳定）。
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desiredByKey.ContainsKey(keySelector(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        // 2) 同键元素就地更新。
        if (apply is not null)
        {
            foreach (T item in target)
            {
                if (desiredByKey.TryGetValue(keySelector(item), out T? fresh))
                {
                    apply(item, fresh);
                }
            }
        }

        // 3) 新增缺失元素，并把已有元素移动到正确位置。
        //    注意：desired 里可能出现重复键（例如两个模块上报了相同基地址、或基地址为 0），
        //    此时若按下标 i 去 Move，i 可能超出 target.Count 而抛 ArgumentOutOfRangeException。
        //    这里按"每个键只处理第一次出现"的方式跳过重复项，并对移动目标做边界保护。
        var handledKeys = new HashSet<TKey>();
        int targetIndex = 0;

        foreach (T wanted in desired)
        {
            TKey key = keySelector(wanted);
            if (!handledKeys.Add(key))
            {
                // 重复键：忽略后面的重复项
                continue;
            }

            int currentIndex = IndexOfKey(target, key, keySelector);

            if (currentIndex < 0)
            {
                target.Insert(Math.Min(targetIndex, target.Count), wanted);
            }
            else if (currentIndex != targetIndex && targetIndex < target.Count)
            {
                target.Move(currentIndex, targetIndex);
            }

            targetIndex++;
        }
    }

    private static int IndexOfKey<T, TKey>(ObservableCollection<T> collection, TKey key, Func<T, TKey> keySelector)
        where TKey : notnull
    {
        for (int i = 0; i < collection.Count; i++)
        {
            if (EqualityComparer<TKey>.Default.Equals(keySelector(collection[i]), key))
            {
                return i;
            }
        }

        return -1;
    }
}
