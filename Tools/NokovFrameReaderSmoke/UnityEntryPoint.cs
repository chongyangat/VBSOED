using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class NokovSmokeUnityEntryPoint
{
    public static void Run()
    {
        string output = Environment.GetEnvironmentVariable("NOKOV_SMOKE_OUTPUT");
        try
        {
            if (string.IsNullOrEmpty(output)) throw new InvalidOperationException("NOKOV_SMOKE_OUTPUT is required");
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "unity-version.txt"), Application.unityVersion);
            int status = NokovFrameReaderSmoke.Run(output);
            Debug.Log("NOKOV_SMOKE_COMPLETE status=" + status + " output=" + output);
            EditorApplication.Exit(status);
        }
        catch (Exception error)
        {
            if (!string.IsNullOrEmpty(output)) File.WriteAllText(Path.Combine(output, "runner-error.txt"), error.ToString());
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }
}
