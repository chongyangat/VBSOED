using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using GameLogic;
using GameLogic.Supermarket;
using UnityEngine;

internal static class IconLoadSmoke
{
    public static async Task Run(Action<bool, string> check)
    {
        GameModule.Resource = new FakeIconResources();
        var row = new TaskShowerController { m_ProductImgShower = new UnityEngine.UI.Image() };
        Task white = row.SetImage("white"), puer = row.SetImage("puer");
        await row.SetImage("puer");
        check(GameModule.Resource.Pending.Count == 2, "Same pending icon does not load twice");
        Sprite whiteSprite = new Sprite(), puerSprite = new Sprite();
        GameModule.Resource.Complete("puer", puerSprite); await puer;
        check(row.m_ProductImgShower.sprite == puerSprite && row.m_ProductImgShower.preserveAspect, "New-round icon displayed without stretching");
        GameModule.Resource.Complete("white", whiteSprite); await white;
        check(row.m_ProductImgShower.sprite == puerSprite, "Late previous-round icon cannot overwrite the current tea");
        check(GameModule.Resource.Unloaded.Count == 1 && GameModule.Resource.Unloaded[0] == whiteSprite, "Obsolete async icon released once");
        Task black = row.SetImage("black");
        check(row.m_ProductImgShower.sprite == null && GameModule.Resource.Unloaded.Contains(puerSprite), "Starting a new icon clears stale artwork and unloads the old sprite");
        typeof(TaskShowerController).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(row, null);
        var blackSprite = new Sprite(); GameModule.Resource.Complete("black", blackSprite); await black;
        check(row.m_ProductImgShower.sprite == null && GameModule.Resource.Unloaded.Contains(blackSprite), "Destroyed row rejects and releases its pending completion");
        check(GameModule.Resource.Unloaded.Count == 3, "Three loaded icons each released exactly once");

        GameModule.Resource = new FakeIconResources();
        row = new TaskShowerController { m_ProductImgShower = new UnityEngine.UI.Image() };
        white = row.SetImage("white"); GameModule.Resource.Complete("white", whiteSprite); await white;
        await row.SetImage("white");
        check(GameModule.Resource.Pending.Count == 1 && GameModule.Resource.Unloaded.Count == 0, "Repeated displayed URL retains the existing sprite");
        typeof(TaskShowerController).GetMethod("OnDestroy", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(row, null);
        check(GameModule.Resource.Unloaded.Count == 1 && GameModule.Resource.Unloaded[0] == whiteSprite, "Destroy releases the displayed sprite once");
    }
}

namespace UnityEngine
{
    public class Sprite { }
    public struct Color
    {
        public static Color white, green, blue;
    }
}
namespace UnityEngine.UI
{
    public class Image { public Sprite sprite; public bool preserveAspect; }
    public class Toggle { public bool isOn; }
}
namespace TMPro
{
    public enum FontStyles { Normal, Bold }
    public class TextMeshProUGUI { public string text; public UnityEngine.Color color; public FontStyles fontStyle; }
}
namespace Cysharp.Threading.Tasks { }
namespace GameLogic
{
    public static class GameModule { public static FakeIconResources Resource = new FakeIconResources(); }
    public sealed class FakeIconResources
    {
        public readonly Dictionary<string, TaskCompletionSource<Sprite>> Pending = new Dictionary<string, TaskCompletionSource<Sprite>>();
        public readonly List<Sprite> Unloaded = new List<Sprite>();
        public async Task<T> LoadAssetAsync<T>(string url)
        {
            var source = new TaskCompletionSource<Sprite>(); Pending.Add(url, source);
            return (T)(object)await source.Task;
        }
        public void Complete(string url, Sprite sprite) => Pending[url].SetResult(sprite);
        public void UnloadAsset(Sprite sprite) => Unloaded.Add(sprite);
    }
}
