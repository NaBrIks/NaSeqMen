// SPDX-License-Identifier: MIT
namespace NaSeqMen.Nodes.Conversations;

internal static class ChatDisplayOrder
{
    internal static T[] Sort<T>(IEnumerable<T> candidates, Func<T, string> state,
        Func<T, DateTimeOffset?> openedAt)
        => candidates.OrderBy(row => state(row) switch
            {
                "attention" => 0,
                "ready" => 1,
                "working" => 2,
                _ => 3
            })
            .ThenByDescending(row => state(row) == "read" ? openedAt(row) : null)
            .ToArray();
}
