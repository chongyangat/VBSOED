using Newtonsoft.Json.Linq;
using System;
using UnityEngine;
using UnityEngine.Networking;

namespace NG.AISpeech
{
    public static class BaiduCloudAPI
    {
        private static string APIKey = "pXq5XHy0OCD0ikk1lWkMr2Nr";
        private static string SecretKey = "C91n7F2DjPNUmNmPZw5xoYWpCShxRv0a";
        private static string token = "";
        private static bool hasInit=>string.IsNullOrEmpty(token) == false;
        private static void GetAccessToken(Action<bool> onend) 
        {
            string url = $"https://aip.baidubce.com/oauth/2.0/token";//?client_id={APIKey}&client_secret={SecretKey}&grant_type=client_credentials";
            WWWForm form = new WWWForm();
            form.AddField("client_id", APIKey);
            form.AddField("client_secret", SecretKey);
            form.AddField("grant_type", "client_credentials");
            HttpUtil.Post(url, form, (result) => 
            {
                if (result == null) 
                {
                    Debug.LogError($"鉴权失败:未知错误");
                    onend?.Invoke(false);
                    return;
                }
                Debug.Log($"鉴权结果:{result}");
                if (result.ContainsKey("error")) 
                {
                    onend?.Invoke(false);
                    var error = (string)result.GetValue("error_description");
                    Debug.LogError($"鉴权失败:{error}");
                    return;
                }
                Debug.Log($"鉴权成功:{result}");
                token = (string)result.GetValue("access_token");
                onend?.Invoke(true);
            });
        }

        public static void SpeechToText(byte[] audioData, Action<string> onend) 
        {
            if (audioData == null || audioData.Length == 0) return;
            void ToText() 
            {
                string url = $"https://vop.baidu.com/server_api";
                JObject json = new()
                {
                    { "format", "wav" },
                    { "rate", AudioRecorder.outputSampleRate },
                    { "channel", 1 },
                    { "cuid", GetCuid() },
                    { "speech", Convert.ToBase64String(audioData) },
                    { "len", audioData.Length },
                    { "token", token }
                };
                HttpUtil.PostJson(url, json.ToString(), (result) =>
                {
                    if (result == null)
                    {
                        Debug.LogError($"语音识别失败:未知错误");
                        onend?.Invoke(null);
                        return;
                    }
                    Debug.Log($"语音识别结果:{result}");
                    if ((int)result.GetValue("err_no") != 0)
                    {
                        onend?.Invoke(null);
                        var error = (string)result.GetValue("err_msg");
                        Debug.LogError($"语音识别失败:{error}");
                        return;
                    }
                    Debug.Log($"语音识别成功:{result}");
                    var contentArr = (JArray)result.GetValue("result");
                    string content = "";
                    if (contentArr != null)
                    {
                        var d = contentArr;
                        int length = d.Count;
                        if (length > 0)
                        {
                            for (int i = 0; i < length; i++)
                            {
                                if (string.IsNullOrEmpty(content) == false)
                                    content += ";";
                                var jobj = (string)d[i];
                                content += jobj;
                            }
                        }
                    }
                    onend?.Invoke(content);
                });
            }
            if (hasInit)
                ToText();
            else 
            {
                GetAccessToken((r) => 
                {
                    if (r)
                        ToText();
                    else
                        Debug.Log("鉴权失败，无法进行语音识别");
                });
            }
        }

        public static void TextToSpeech(string content, Action<AudioClip> onend) 
        {
            if (string.IsNullOrEmpty(content)) return;
            void ToSpeech() 
            {
                //content = "您好，我是度小美，有什么问题您可以随时问我";
                Debug.Log($"开始语音合成:{content}");
                string encodedText = UnityWebRequest.EscapeURL(content);
                string url = $"https://tsn.baidu.com/text2audio";
                url = $"https://tsn.baidu.com/text2audio?tex={encodedText}&tok={token}&cuid={GetCuid()}&ctp=1&lan=zh&spd=5&pit=5&vol=5&per=0&aue=3";
                //WWWForm form = new WWWForm();
                //form.AddField("tok", token);
                //form.AddField("cuid", GetCuid());
                //form.AddField("tex", content);
                //form.AddField("ctp", "1");
                //form.AddField("lan", "zh");
                //form.AddField("spd", "5");
                //form.AddField("pit", "5");
                //form.AddField("vol", "5");
                //form.AddField("per", "0");
                //form.AddField("aue", "3");
                HttpUtil.PostAudio(url, (result) =>
                {
                    if (result == null)
                    {
                        Debug.LogError($"语音合成失败:未知错误");
                        onend?.Invoke(null);
                        return;
                    }
                    Debug.Log($"语音合成成功:{result.length}");
                    onend?.Invoke(result);
                });
            }
            if (hasInit)
                ToSpeech();
            else
            {
                GetAccessToken((r) =>
                {
                    if (r)
                        ToSpeech();
                    else
                        Debug.Log("鉴权失败，无法进行语音合成");
                });
            }
        }

        private static string GetCuid() 
        {
            string deviceId = SystemInfo.deviceUniqueIdentifier;
            if (deviceId.Length > 59) 
                deviceId = deviceId.Substring(0, 59);
            return deviceId;
        }
    }
}
