using System;
using UnityEngine;
using UnityOpus;
using Logger = IPA.Logging.Logger;
using Object = UnityEngine.Object;

namespace SaberChat
{
    internal sealed class RoomVoice
    {
        private const int Rate = 48000, Frame = Rate / 50;
        private const SamplingFrequency Frequency = SamplingFrequency.Frequency_48000;
        private readonly Speaker[] speakers = new Speaker[Protocol.Limit + 1];
        private readonly byte[] compressed = new byte[Protocol.MaxAudio];
        private readonly float[] samples = new float[Frame];
        private Encoder encoder;
        private AudioClip microphone;
        private float[] input;
        private int cursor;
        private uint sequence;
        private float lastRead;
        private string failure;
        internal bool Ready;
        internal string Status => failure ?? (microphone ? "Mic ON - room broadcast" : "Mic off");

        internal void Toggle(Logger log)
        {
            if (microphone) { StopMic(); return; }
            failure = null;
            if (!Ready) { failure = "Connect to a voice server first"; return; }
            try
            {
                if (Microphone.devices.Length == 0 || Microphone.IsRecording(null))
                {
                    failure = "No available default mic";
                    return;
                }
                encoder = new Encoder(Frequency, NumChannels.Mono, OpusApplication.VoIP) { Bitrate = 24000 };
                microphone = Microphone.Start(null, true, 1, Rate);
                if (!microphone || microphone.frequency != Rate || microphone.channels < 1)
                    throw new InvalidOperationException("Cannot open default mic at 48 kHz");
                input = new float[Frame * microphone.channels];
                cursor = 0;
                lastRead = Time.realtimeSinceStartup;
            }
            catch (Exception e) { Fail(log, e); }
        }

        private void Fail(Logger log, Exception e)
        {
            StopMic();
            failure = "Mic unavailable";
            log.Warn($"Voice capture stopped: {e.Message}");
        }

        internal void StopMic()
        {
            failure = null;
            if (microphone)
            {
                Microphone.End(null);
                Object.Destroy(microphone);
                microphone = null;
            }
            encoder?.Dispose();
            encoder = null;
            input = null;
            Array.Clear(samples, 0, samples.Length);
        }

        internal void Capture(Action<byte[]> send, Logger log)
        {
            if (!microphone) return;
            try
            {
                int end = Microphone.GetPosition(null);
                float now = Time.realtimeSinceStartup;
                if (end < 0 || now - lastRead > 2f)
                    throw new InvalidOperationException("Mic stalled");
                int length = microphone.samples;
                int available = (end - cursor + length) % length;
                // Drop stale audio after a scene load instead of broadcasting a backlog.
                if (available > 3 * Frame)
                {
                    cursor = (end - Frame + length) % length;
                    available = Frame;
                }
                for (; available >= Frame; available -= Frame)
                {
                    if (!microphone.GetData(input, cursor)) throw new InvalidOperationException("Mic read failed");
                    cursor = (cursor + Frame) % length;
                    lastRead = now;
                    int channels = input.Length / Frame;
                    for (int i = 0; i < Frame; i++)
                    {
                        float sum = 0;
                        for (int c = 0; c < channels; c++) sum += input[i * channels + c];
                        samples[i] = sum / channels;
                    }
                    int count = encoder.Encode(samples, Frame, compressed);
                    if (count <= 0) throw new InvalidOperationException("Opus encode failed");
                    var packet = Protocol.Packet(Protocol.Voice);
                    Array.Resize(ref packet, Protocol.AudioHeader + count);
                    BitConverter.GetBytes(++sequence).CopyTo(packet, 5);
                    Buffer.BlockCopy(compressed, 0, packet, Protocol.AudioHeader, count);
                    send(packet);
                }
            }
            catch (System.Net.Sockets.SocketException) { throw; }
            catch (Exception e) { Fail(log, e); }
        }

        internal void Receive(int id, GameObject root, byte[] data, Logger log)
        {
            if (!Ready) return;
            try
            {
                if (speakers[id] == null) speakers[id] = new Speaker(root);
                speakers[id].Push(data);
            }
            catch (Exception e)
            {
                Remove(id);
                log.Warn($"Voice playback failed: {e.Message}");
            }
        }

        internal void Remove(int id)
        {
            speakers[id]?.Dispose();
            speakers[id] = null;
        }

        private sealed class Speaker : IDisposable
        {
            private readonly Decoder decoder = new Decoder(Frequency, NumChannels.Mono);
            private readonly byte[] encoded = new byte[Protocol.MaxAudio];
            private readonly float[] decoded = new float[Frame];
            private readonly float[] queue = new float[Frame * 8];
            private readonly Transform head;
            private readonly AudioSource source;
            private readonly AudioClip clip;
            private int read, count;
            private bool buffered, received;
            private uint sequence;

            internal Speaker(GameObject root)
            {
                head = root.transform.Find("Head");
                var emitter = new GameObject("SaberChat Voice");
                emitter.transform.SetParent(root.transform, false);
                source = emitter.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 1f;
                source.dopplerLevel = 0;
                source.rolloffMode = AudioRolloffMode.Linear;
                source.minDistance = 1f;
                source.maxDistance = 12f;
                source.loop = true;
                clip = AudioClip.Create("SaberChat Voice", Rate, 1, Rate, true, ReadAudio);
                source.clip = clip;
            }

            internal void Push(byte[] data)
            {
                uint next = BitConverter.ToUInt32(data, 5);
                if (received && unchecked((int)(next - sequence)) <= 0) return;
                int size = data.Length - Protocol.AudioHeader;
                Buffer.BlockCopy(data, Protocol.AudioHeader, encoded, 0, size);
                if (decoder.Decode(encoded, size, decoded, 0) != Frame) return;
                sequence = next;
                received = true;
                if (head) source.transform.position = head.position;
                lock (queue)
                {
                    if (count + Frame > queue.Length)
                    {
                        read = (read + Frame) % queue.Length;
                        count -= Frame;
                    }
                    int write = (read + count) % queue.Length;
                    int first = Math.Min(Frame, queue.Length - write);
                    Array.Copy(decoded, 0, queue, write, first);
                    Array.Copy(decoded, first, queue, 0, Frame - first);
                    count += Frame;
                }
                if (!source.isPlaying) source.Play();
            }

            // Unity calls this on its mixer thread. Never touch scene objects here.
            private void ReadAudio(float[] output)
            {
                lock (queue)
                {
                    if (count >= 3 * Frame) buffered = true;
                    int n = buffered ? Math.Min(count, output.Length) : 0;
                    int first = Math.Min(n, queue.Length - read);
                    Array.Copy(queue, read, output, 0, first);
                    Array.Copy(queue, 0, output, first, n - first);
                    Array.Clear(output, n, output.Length - n);
                    read = (read + n) % queue.Length;
                    count -= n;
                    if (n < output.Length) buffered = false;
                }
            }

            public void Dispose()
            {
                if (source)
                {
                    source.Stop();
                    Object.Destroy(source.gameObject);
                }
                if (clip) Object.Destroy(clip);
                decoder.Dispose();
            }
        }
    }
}
