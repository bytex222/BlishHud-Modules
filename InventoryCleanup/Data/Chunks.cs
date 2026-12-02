using System.Collections.Generic;
using System.Linq;

namespace Bytex.InventoryCleanup.Data
{
    internal static class Chunks
    {
        /// <summary>The list in pieces of at most <paramref name="size"/>, in order: ids per API page, pages per wiki query.</summary>
        public static IEnumerable<List<T>> Of<T>(IReadOnlyList<T> items, int size)
        {
            for (int start = 0; start < items.Count; start += size) yield return items.Skip(start).Take(size).ToList();
        }
    }
}
