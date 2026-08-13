using System;
using UnityEngine;
using UnityEngine.UI;

public class Test : MonoBehaviour
{
    #region U3D



    private void OnEnable()
    {
        long currentTicks = DateTime.Now.ToUniversalTime().Ticks;
        Debug.Log($"currentTicks: {currentTicks}");
        long currentTicks2 = DateTime.UtcNow.Ticks;
        Debug.Log($"currentTicks2: {currentTicks2}");
        Debug.Log($"currentTicks2 - currentTicks: {currentTicks2 - currentTicks}");
        long currentTicks3 = DateTime.Now.Ticks;
        Debug.Log($"currentTicks3: {currentTicks3}");
        Debug.Log($"currentTicks3 - currentTicks: {currentTicks3 - currentTicks}");

    }

    void Update()
    {
        // if (Time.time - m_LastRefreshTime > m_RefreshInterval)
        // {
        //     var log = $"FPS:{(1.0f / Time.deltaTime).ToString("f0")}({Application.version})";
        //     m_InfoShower.text = log;
        //     // 
        //     m_LastRefreshTime = Time.time;
        // }
    }

    #endregion
}
