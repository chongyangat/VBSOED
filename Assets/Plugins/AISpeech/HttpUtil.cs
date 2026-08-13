using Newtonsoft.Json.Linq;
using System;
using UnityEngine;
using UnityEngine.Networking;

namespace NG.AISpeech
{
    public static class HttpUtil
    {
        
        public static void Post(string url, WWWForm form, Action<JObject> onend, bool jsonHeader = true)
        {
            Debug.Log($"url:{url}");
            if (string.IsNullOrEmpty(url))
            {
                onend?.Invoke(null);
                return;
            }
            Debug.Log($"url:{url} data:{System.Text.Encoding.UTF8.GetString(form.data)}");
            UnityWebRequest request = UnityWebRequest.Post(url, form);
            if (jsonHeader)
            {
                request.SetRequestHeader("Content-Type", "application/json");
                request.SetRequestHeader("Accept", "application/json");
            }
            else
            {
                request.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
                request.SetRequestHeader("Accept", "*/*");
            }
            SendWebRequest(request, (r) =>
            {
                if (!string.IsNullOrEmpty(r.error))
                {
                    Debug.LogError($"url:{url} error:{r.error}");
                    onend?.Invoke(null);
                    return;
                }
                var text = r.downloadHandler.text;
                if (string.IsNullOrEmpty(text)) text = string.Empty;
                var result = JObject.Parse(text);
                Debug.Log($"url:{url} request:{text}");
                onend(result);
            });
        }

        public static void PostAudio(string url, Action<AudioClip> onend)
        {
            Debug.Log($"url:{url}");
            if (string.IsNullOrEmpty(url))
            {
                onend?.Invoke(null);
                return;
            }
            UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(url, AudioType.MPEG);
            //UnityWebRequest request = UnityWebRequest.Post(url, form);
            request.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
            request.SetRequestHeader("Accept", "*/*");
            SendWebRequest(request, (r) =>
            {
                if (!string.IsNullOrEmpty(r.error))
                {
                    Debug.LogError($"url:{url} error:{r.error}");
                    onend?.Invoke(null);
                    return;
                }
                AudioClip clip = DownloadHandlerAudioClip.GetContent(r);
                // 用File保存音频到文件，用于试听
                //System.IO.File.WriteAllBytes(Application.dataPath + "/../voice.mp3", r.downloadHandler.data);
                onend(clip);
            });
        }

        public static void PostJson(string url, string json, Action<JObject> onend, bool jsonHeader = true)
        {
            Debug.Log($"url:{url}");
            if (string.IsNullOrEmpty(url))
            {
                onend?.Invoke(null);
                return;
            }
            Debug.Log($"url:{url} data:{json}");
            UnityWebRequest request = UnityWebRequest.Post(url, "POST", "application/json");
            byte[] bodyRaw = System.Text.Encoding.UTF8.GetBytes(json);
            request.uploadHandler.Dispose();
            request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            request.downloadHandler.Dispose();
            request.downloadHandler = new DownloadHandlerBuffer();
            if (jsonHeader)
            {
                request.SetRequestHeader("Content-Type", "application/json");
                request.SetRequestHeader("Accept", "application/json");
            }
            else
            {
                request.SetRequestHeader("Content-Type", "application/x-www-form-urlencoded");
                request.SetRequestHeader("Accept", "*/*");
            }
            SendWebRequest(request, (r) =>
            {
                if (!string.IsNullOrEmpty(r.error))
                {
                    Debug.LogError($"url:{url} error:{r.error}");
                    onend?.Invoke(null);
                    return;
                }
                var text = r.downloadHandler.text;
                Debug.Log($"url:{url} response:{text}");
                if (string.IsNullOrEmpty(text))
                {
                    text = string.Empty;
                    onend(null);
                }
                else
                {
                    var result = JObject.Parse(text);
                    onend(result);
                }
            });
        }

        public static void SendWebRequest(UnityWebRequest request, Action<UnityWebRequest> onend)
        {
            request.SendWebRequest();
            request.disposeDownloadHandlerOnDispose = true;
            request.disposeUploadHandlerOnDispose = true;
            HttpRequestCheck.Add(request, (r) =>
            {
                try
                {
                    onend(r);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                finally
                {
                    r.Abort();
                    r.Dispose();
                }
            });

            //App.my.uiSystem.Waiting.Show();
            //TimerMgrObj.Instance.AddUpdate(() =>
            //{
            //    if (!request.isDone)
            //        return true;
            //    try
            //    {
            //        onend(request);
            //    }
            //    catch (Exception e)
            //    {
            //        Debug.LogException(e);
            //    }
            //    finally
            //    {
            //        request.Abort();
            //        request.Dispose();
            //        App.my.uiSystem.Waiting.Hide();
            //    }
            //    return false;
            //});
        }
    }
}
