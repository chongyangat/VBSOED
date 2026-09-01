using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

public class GazeTrackingRecordingTest
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;

    private static Type MetricsSystemType =>
        Type.GetType("GameLogic.EyesTrackingMetricsSystem, GameLogic", true);

    [Test]
    public void EmptyRecording_PrecreatesHeaderOnlyCsv()
    {
        string csvPath = CreateUniqueCsvPath();

        try
        {
            InvokeStatic("EnsureSaveFileExists", csvPath);

            Assert.IsTrue(File.Exists(csvPath));
            string[] lines = File.ReadAllLines(csvPath);
            Assert.AreEqual(1, lines.Length);
            Assert.AreEqual(15, lines[0].Split(',').Length);
            StringAssert.StartsWith("日期,时间,额中X", lines[0]);
        }
        finally
        {
            DeleteIfExists(csvPath);
        }
    }

    [Test]
    public void StopSaveThread_DrainsQueueAndSeparatesSessions()
    {
        object metricsSystem = Activator.CreateInstance(MetricsSystemType);
        string firstCsvPath = CreateUniqueCsvPath();
        string secondCsvPath = CreateUniqueCsvPath();

        try
        {
            StartSession(metricsSystem, firstCsvPath);
            EnqueueLines(metricsSystem, "first", 256);
            InvokeInstance(metricsSystem, "StopSaveThread");

            string[] firstLines = File.ReadAllLines(firstCsvPath);
            Assert.AreEqual(257, firstLines.Length);
            for (int i = 0; i < 256; i++)
            {
                Assert.AreEqual($"first-{i}", firstLines[i + 1]);
            }

            InvokeInstance(metricsSystem, "SaveFixationData", Vector2.zero, 100, 10);
            Assert.AreEqual(0, GetQueue(metricsSystem).Count);

            StartSession(metricsSystem, secondCsvPath);
            EnqueueLines(metricsSystem, "second", 1);
            InvokeInstance(metricsSystem, "StopSaveThread");

            string[] secondLines = File.ReadAllLines(secondCsvPath);
            Assert.AreEqual(2, secondLines.Length);
            Assert.AreEqual("second-0", secondLines[1]);
        }
        finally
        {
            InvokeInstance(metricsSystem, "StopSaveThread");
            DeleteIfExists(firstCsvPath);
            DeleteIfExists(secondCsvPath);
        }
    }

    [Test]
    public void DataLevelReset_PreservesNativeFixationModuleAndHandle()
    {
        Type managerType = Type.GetType(
            "XNF.BaseFrame.EyeTracking.ETDataModuleManager, GameLogic",
            true);
        Type moduleType = Type.GetType(
            "XNF.BaseFrame.EyeTracking.NativeFixationDataModule, GameLogic",
            true);
        object manager = managerType.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)
            ?.GetValue(null);
        MethodInfo clearAllModules = managerType.GetMethod("ClearAllModules");

        Assert.NotNull(manager);
        Assert.NotNull(clearAllModules);

        try
        {
            clearAllModules.Invoke(manager, null);
            managerType.GetMethod("Initialize")?.Invoke(manager, null);

            MethodInfo initializeModule = FindGenericMethod(managerType, "InitializeModule", 1)
                .MakeGenericMethod(moduleType);
            object module = initializeModule.Invoke(
                manager,
                new object[] { new object[] { 40f, 100 } });
            FieldInfo nativeHandleField = moduleType.GetField("m_nativeHandle", PrivateInstance);

            Assert.NotNull(module);
            Assert.NotNull(nativeHandleField);
            Assert.AreEqual(true, moduleType.GetProperty("IsInitialized")?.GetValue(module));
            var handleBeforeReset = (IntPtr)nativeHandleField.GetValue(module);
            Assert.AreNotEqual(IntPtr.Zero, handleBeforeReset);

            managerType.GetMethod("ClearDataFromAllModules")?.Invoke(manager, null);

            MethodInfo getModule = FindGenericMethod(managerType, "GetModule", 0)
                .MakeGenericMethod(moduleType);
            object moduleAfterReset = getModule.Invoke(manager, null);
            Assert.AreSame(module, moduleAfterReset);
            Assert.AreEqual(true, moduleType.GetProperty("IsInitialized")?.GetValue(moduleAfterReset));
            Assert.AreEqual(handleBeforeReset, (IntPtr)nativeHandleField.GetValue(moduleAfterReset));
        }
        finally
        {
            clearAllModules.Invoke(manager, null);
        }
    }

    [Test]
    public void RecordingBoundaries_UseDataResetInsteadOfModuleDestruction()
    {
        string[] sourcePaths =
        {
            Path.Combine(
                Application.dataPath,
                "GameScripts/HotFix/GameLogic/Server/System/EyesTracking/EyesTrackingMetricsSystem.cs"),
            Path.Combine(
                Application.dataPath,
                "GameScripts/HotFix/GameLogic/Server/System/MainLogicSystem/MainLogicSystem.cs")
        };

        foreach (string sourcePath in sourcePaths)
        {
            string source = File.ReadAllText(sourcePath);
            StringAssert.Contains(
                "ETDataModuleManager.Instance.ClearDataFromAllModules();",
                source,
                sourcePath);
            StringAssert.DoesNotContain(
                "ETDataModuleManager.Instance.Clear();",
                source,
                sourcePath);
        }
    }

    private static void StartSession(object metricsSystem, string csvPath)
    {
        MetricsSystemType.GetField("m_SaveFilePath", PrivateInstance)
            ?.SetValue(metricsSystem, csvPath);
        InvokeStatic("EnsureSaveFileExists", csvPath);
        Assert.AreEqual(true, InvokeInstance(metricsSystem, "StartSaveThread"));
    }

    private static void EnqueueLines(object metricsSystem, string prefix, int count)
    {
        Queue<string> queue = GetQueue(metricsSystem);
        object queueLock = MetricsSystemType
            .GetField("m_QueueLock", PrivateInstance)
            ?.GetValue(metricsSystem);
        var dataEvent = (AutoResetEvent)MetricsSystemType
            .GetField("m_DataEvent", PrivateInstance)
            ?.GetValue(metricsSystem);

        Assert.NotNull(queue);
        Assert.NotNull(queueLock);
        Assert.NotNull(dataEvent);

        lock (queueLock)
        {
            for (int i = 0; i < count; i++)
            {
                queue.Enqueue($"{prefix}-{i}");
            }
        }

        dataEvent.Set();
    }

    private static Queue<string> GetQueue(object metricsSystem)
    {
        var queue = (Queue<string>)MetricsSystemType
            .GetField("m_DataQueue", PrivateInstance)
            ?.GetValue(metricsSystem);
        Assert.NotNull(queue);
        return queue;
    }

    private static MethodInfo FindGenericMethod(Type type, string methodName, int parameterCount)
    {
        foreach (MethodInfo method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public))
        {
            if (method.Name == methodName &&
                method.IsGenericMethodDefinition &&
                method.GetParameters().Length == parameterCount)
            {
                return method;
            }
        }

        Assert.Fail($"Missing generic method: {type.FullName}.{methodName}");
        return null;
    }

    private static object InvokeInstance(object instance, string methodName, params object[] args)
    {
        MethodInfo method = MetricsSystemType.GetMethod(methodName, PrivateInstance);
        Assert.NotNull(method, $"Missing private instance method: {methodName}");
        return method.Invoke(instance, args);
    }

    private static object InvokeStatic(string methodName, params object[] args)
    {
        MethodInfo method = MetricsSystemType.GetMethod(methodName, PrivateStatic);
        Assert.NotNull(method, $"Missing private static method: {methodName}");
        return method.Invoke(null, args);
    }

    private static string CreateUniqueCsvPath()
    {
        string directory = Path.Combine(
            Application.dataPath,
            "..",
            "Temp",
            "GazeTrackingRecordingTest");
        return Path.Combine(directory, Guid.NewGuid().ToString("N") + ".csv");
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
