using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class CsvSmokeUnityEntryPoint
{
    public static void Run()
    {
        string output = Environment.GetEnvironmentVariable("CSV_SMOKE_OUTPUT");
        try
        {
            if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("CSV_SMOKE_OUTPUT is required");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "unity-version.txt"), Application.unityVersion);
            int result = CsvAllocationSmoke.Run(output);
            Debug.Log("CSV_SMOKE_COMPLETE status=" + result + " output=" + output);
            EditorApplication.Exit(result);
        }
        catch (Exception error)
        {
            if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, "runner-error.txt"), error.ToString());
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }
}
