using System;

namespace CityMcp
{
    /// <summary>A save name that no save on disk has yet. Apart from Saves.cs so that it can be tested without the game.</summary>
    internal static class SaveName
    {
        public static string Free(string wanted, Func<string, bool> taken, int tries = 50)
        {
            for (int i = 1; i <= tries; i++)
            {
                string n = i == 1 ? wanted : $"{wanted} ({i})";
                if (!taken(n)) return n;
            }
            throw new ToolError($"There are already saves named \"{wanted}\" and {tries - 1} more like it. Nothing was saved, and the test city was not loaded.");
        }
    }
}
