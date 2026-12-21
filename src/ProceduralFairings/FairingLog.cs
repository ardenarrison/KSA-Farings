// Copyright 2026 Arden Arrison
// SPDX-License-Identifier: Apache-2.0

using System;
using Brutal.Logging;
using Brutal.Logging.Internal;

namespace ProceduralFairings;

/// <summary>Writes to the game's log file (My Games/Kitten Space Agency/logs) with a [ProceduralFairings] prefix.</summary>
internal static class FairingLog
{
    public static void Info(string message)
    {
        try
        {
            DefaultCategory.Log.Info((LogString<Information>)("[ProceduralFairings] " + message), "Info", "ProceduralFairings", 0);
        }
        catch
        {
            Console.WriteLine("[ProceduralFairings] " + message);
        }
    }

    public static void Error(string message, Exception? ex = null)
    {
        string text = "[ProceduralFairings] " + message + (ex != null ? ": " + ex : string.Empty);
        try
        {
            DefaultCategory.Log.Error((LogString<Error>)text, "Error", "ProceduralFairings", 0);
        }
        catch
        {
            Console.WriteLine(text);
        }
    }
}
