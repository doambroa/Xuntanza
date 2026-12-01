using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xuntanza.Audio
{
    public enum NodeKind { Mic, App, Loopback, Output }

    public sealed class NodeData
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public NodeKind Kind { get; set; }
        public string Key { get; set; }        // id de dispositivo o nombre de ejecutable
        public string Label { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public float Gain { get; set; } = 1f;
        public bool Muted { get; set; }
        public bool IsSource => Kind != NodeKind.Output;
    }

    public sealed class LinkData
    {
        public string From { get; set; }
        public string To { get; set; }
    }

    public sealed class GraphData
    {
        public List<NodeData> Nodes { get; set; } = new List<NodeData>();
        public List<LinkData> Links { get; set; } = new List<LinkData>();
        public bool TipDismissed { get; set; }
        public bool TrayHintShown { get; set; }
        public bool VirtualMicAdded { get; set; }

        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Xuntanza");
        public static string FilePath => Path.Combine(Folder, "grafo.json");
        private static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { WriteIndented = true };

        public static GraphData Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<GraphData>(File.ReadAllText(FilePath)) ?? new GraphData();
            }
            catch { }
            return null;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
                File.Move(tmp, FilePath, true);
            }
            catch { }
        }
    }

    /// <summary>Mantiene vivas las fuentes, salidas y cables según el grafo.</summary>
    public sealed class Engine : IDisposable
    {
        public GraphData Graph { get; }
        private readonly Dictionary<string, AudioSource> _sources = new Dictionary<string, AudioSource>();
        private readonly Dictionary<string, AudioSink> _sinks = new Dictionary<string, AudioSink>();
        private readonly Dictionary<(string, string), RingBuffer> _links = new Dictionary<(string, string), RingBuffer>();

        public Engine(GraphData g)
        {
            Graph = g;
            foreach (var n in g.Nodes) CreateRuntime(n);
            foreach (var l in g.Links.ToList())
                if (!Wire(l.From, l.To)) g.Links.Remove(l);
            Reconcile();
        }

        private void CreateRuntime(NodeData n)
        {
            switch (n.Kind)
            {
                case NodeKind.Mic: _sources[n.Id] = new DeviceCaptureSource(n.Key, false); break;
                case NodeKind.Loopback: _sources[n.Id] = new DeviceCaptureSource(n.Key, true); break;
                case NodeKind.App: _sources[n.Id] = new AppSource(n.Key); break;
                case NodeKind.Output: _sinks[n.Id] = new AudioSink(n.Key); break;
            }
            ApplyGain(n);
        }

        public void ApplyGain(NodeData n)
        {
            if (_sources.TryGetValue(n.Id, out var s)) { s.Gain = n.Gain; s.Muted = n.Muted; }
            if (_sinks.TryGetValue(n.Id, out var k)) { k.Gain = n.Gain; k.Muted = n.Muted; }
        }

        public void AddNode(NodeData n)
        {
            Graph.Nodes.Add(n);
            CreateRuntime(n);
            Reconcile();
        }

        public void RemoveNode(string id)
        {
            foreach (var l in Graph.Links.Where(l => l.From == id || l.To == id).ToList()) Disconnect(l.From, l.To);
            Graph.Nodes.RemoveAll(n => n.Id == id);
            if (_sources.TryGetValue(id, out var s)) { s.Dispose(); _sources.Remove(id); }
            if (_sinks.TryGetValue(id, out var k)) { k.Dispose(); _sinks.Remove(id); }
        }

        /// <summary>Motivo por el que no se puede conectar, o null si se puede.</summary>
        public string CanConnect(string from, string to)
        {
            var a = Graph.Nodes.FirstOrDefault(n => n.Id == from);
            var b = Graph.Nodes.FirstOrDefault(n => n.Id == to);
            if (a == null || b == null || !a.IsSource || b.IsSource) return "Los cables van de una fuente a una salida.";
            if (_links.ContainsKey((from, to))) return "Ya están conectados.";
            if (a.Kind == NodeKind.Loopback && a.Key == b.Key)
                return "Eso haría un bucle: estarías metiendo el sonido de ese dispositivo en él mismo.";
            return null;
        }

        public bool Connect(string from, string to)
        {
            if (CanConnect(from, to) != null) return false;
            if (!Wire(from, to)) return false;
            Graph.Links.Add(new LinkData { From = from, To = to });
            return true;
        }

        private bool Wire(string from, string to)
        {
            if (!_sources.TryGetValue(from, out var s) || !_sinks.TryGetValue(to, out var k)) return false;
            if (_links.ContainsKey((from, to))) return true;
            var rb = new RingBuffer();
            _links[(from, to)] = rb;
            s.AddOutput(rb);
            k.AddInput(rb);
            return true;
        }

        public void Disconnect(string from, string to)
        {
            Graph.Links.RemoveAll(l => l.From == from && l.To == to);
            if (_links.TryGetValue((from, to), out var rb))
            {
                if (_sources.TryGetValue(from, out var s)) s.RemoveOutput(rb);
                if (_sinks.TryGetValue(to, out var k)) k.RemoveInput(rb);
                _links.Remove((from, to));
            }
        }

        public void Reconcile()
        {
            foreach (var s in _sources.Values) { try { s.Reconcile(); } catch { } }
            foreach (var k in _sinks.Values) { try { k.Reconcile(); } catch { } }
        }

        public float TakePeak(string id)
        {
            if (_sources.TryGetValue(id, out var s)) return s.TakePeak();
            if (_sinks.TryGetValue(id, out var k)) return k.TakePeak();
            return 0;
        }

        public (bool ok, string status) StatusOf(string id)
        {
            if (_sources.TryGetValue(id, out var s)) return (s.Ok, s.Status);
            if (_sinks.TryGetValue(id, out var k)) return (k.Ok, k.Status);
            return (false, "");
        }

        public void Dispose()
        {
            foreach (var s in _sources.Values) s.Dispose();
            foreach (var k in _sinks.Values) k.Dispose();
        }
    }
}
