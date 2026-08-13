using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;

namespace NG.AISpeech 
{
    public class AudioRecorder : MonoBehaviour
    {
        private AudioClip recordedClip;
        private bool isRecording = false;

        // 开始录音
        public void StartRecording()
        {
            recordedClip = Microphone.Start(null, false, 120, sampleRate); // 16kHz采样率
            if (recordedClip != null)
            {
                isRecording = true;
                Debug.Log("开始录音...");
            }
        }

        public byte[] StopRecording()
        {
            if (isRecording == false || recordedClip == null) return null;
            Debug.Log("录音结束！");
            int currentPosition = Microphone.GetPosition(null);
            Microphone.End(null);
            isRecording = false;
            Debug.Log($"录音结束！实际录制时长: {(float)currentPosition / sampleRate} 秒");
            AudioClip clip = TrimAudioClip(recordedClip, currentPosition);
            clip = ResampleAudioClip(clip, outputSampleRate);
            var bytes = ConvertAudioClipToWav(clip);
            //SaveWav(bytes);
            return bytes;
        }

        private void SaveWav(byte[] clip)
        {
            string filename = $"{System.DateTime.Now.ToString("yyyy-M-d-H-m-s")}.wav";
            string filePath = Path.Combine(Application.persistentDataPath, filename);
            File.WriteAllBytes(filePath, clip);
            Debug.Log($"WAV 文件已保存: {filePath}");
        }

        private AudioClip TrimAudioClip(AudioClip clip, int recordedSamples)
        {
            if (clip == null || recordedSamples <= 0) return null;

            float[] originalData = new float[clip.samples * clip.channels];
            clip.GetData(originalData, 0);

            float[] trimmedData = new float[recordedSamples * clip.channels];
            System.Array.Copy(originalData, trimmedData, trimmedData.Length);

            AudioClip newClip = AudioClip.Create("RecordClip", recordedSamples, clip.channels, sampleRate, false);
            newClip.SetData(trimmedData, 0);
            return newClip;
        }

        public static AudioClip ResampleAudioClip(AudioClip clip, int targetSampleRate)
        {
            int originalSampleRate = clip.frequency;
            int originalSamples = clip.samples;
            int targetSamples = Mathf.FloorToInt((float)originalSamples * targetSampleRate / originalSampleRate);

            float[] originalData = new float[originalSamples * clip.channels];
            clip.GetData(originalData, 0);

            float[] resampledData = new float[targetSamples * clip.channels];

            for (int i = 0; i < targetSamples; i++)
            {
                float t = (float)i * originalSampleRate / targetSampleRate;
                int idx1 = Mathf.FloorToInt(t);
                int idx2 = Mathf.Min(idx1 + 1, originalSamples - 1);
                float frac = t - idx1;

                for (int j = 0; j < clip.channels; j++)
                {
                    resampledData[i * clip.channels + j] = Mathf.Lerp(originalData[idx1 * clip.channels + j], originalData[idx2 * clip.channels + j], frac);
                }
            }

            AudioClip newClip = AudioClip.Create("ResampledClip", targetSamples, clip.channels, targetSampleRate, false);
            newClip.SetData(resampledData, 0);
            return newClip;
        }


        private static int sampleRate = 44100;//48000;
        public static int outputSampleRate = 16000;
        public static byte[] ConvertAudioClipToWav(AudioClip clip)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(stream))
                {
                    int sampleCount = clip.samples * clip.channels;
                    float[] samples = new float[sampleCount];
                    clip.GetData(samples, 0);
                    short[] intData = new short[sampleCount];

                    for (int i = 0; i < samples.Length; i++)
                    {
                        intData[i] = (short)(samples[i] * short.MaxValue);
                    }

                    // 写入 WAV 头部
                    writer.Write(new char[4] { 'R', 'I', 'F', 'F' });
                    writer.Write(36 + intData.Length * 2); // 文件大小
                    writer.Write(new char[4] { 'W', 'A', 'V', 'E' });

                    writer.Write(new char[4] { 'f', 'm', 't', ' ' });
                    writer.Write(16);
                    writer.Write((ushort)1); // PCM
                    writer.Write((ushort)clip.channels);
                    writer.Write(sampleRate);
                    writer.Write(sampleRate * clip.channels * 2);
                    writer.Write((ushort)(clip.channels * 2));
                    writer.Write((ushort)16);

                    writer.Write(new char[4] { 'd', 'a', 't', 'a' });
                    writer.Write(intData.Length * 2);

                    // 写入 PCM 数据
                    foreach (short data in intData)
                    {
                        writer.Write(data);
                    }

                    return stream.ToArray();
                }
            }
        }
    }
}
