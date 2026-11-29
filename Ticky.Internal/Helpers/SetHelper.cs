namespace Ticky.Internal.Helpers;

public static class SetHelper
{
    /// <summary>Removes the item if the set has it, and adds it otherwise.</summary>
    public static void Toggle<T>(this ISet<T> set, T item)
    {
        if (!set.Remove(item))
            set.Add(item);
    }
}
