using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace NG.AISpeech
{
    public class HttpRequestCheck : MonoBehaviour
    {

        public static HttpRequestCheck instance;
        static List<Data> requests = new List<Data>();
        private class Data 
        {
            public UnityWebRequest request;
            public Action<UnityWebRequest> ondone;
        }

        public static void Add(UnityWebRequest request, Action<UnityWebRequest> ondone) 
        {
            if (instance == null) 
            {
                GameObject go = new GameObject("HttpRequestCheck");
                instance = go.AddComponent<HttpRequestCheck>();
            }
            requests.Add(new Data() { request = request, ondone = ondone});
        }

        private void Update()
        {
            int count = requests.Count;
            for (int i = count - 1; i >= 0; i--) 
            {
                var itor = requests[i];
                if (itor.request.isDone) 
                {
                    itor.ondone?.Invoke(itor.request);
                    requests.RemoveAt(i);
                }
            }
        }
    }
}
