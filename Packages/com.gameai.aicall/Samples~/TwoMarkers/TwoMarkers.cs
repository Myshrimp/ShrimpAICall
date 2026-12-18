using System;
using System.Threading.Tasks;
using GameAI.Calls;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace AICallSamples
{
    public sealed class TwoMarkers : MonoBehaviour
    {
        private AICallCenter _center;

        private void Awake()
        {
            _center = AICallCenter.Instance;
            if (_center == null) _center = new GameObject("AICallCenter").AddComponent<AICallCenter>();
            CreateMarker("left", -3, PrimitiveType.Cube);
            CreateMarker("right", 3, PrimitiveType.Sphere);
        }

        private void CreateMarker(string id, float x, PrimitiveType shape)
        {
            var marker = GameObject.CreatePrimitive(shape);
            marker.name = id;
            marker.transform.position = new Vector3(x, 0, 0);
            _center.Register(marker.AddComponent<Marker>(), id);
        }

        private async void Start()
        {
            try
            {
                await Call(@"{""name"":""left_move"",""arguments"":{""route"":{""Points"":[{""x"":-2,""y"":2,""z"":0},{""x"":-1,""y"":1,""z"":0}],""Mode"":""Forward"",""Seconds"":0.45}}}");
                await Call(@"{""name"":""right_move"",""arguments"":{""route"":{""Points"":[{""x"":1,""y"":1,""z"":0},{""x"":2,""y"":2,""z"":0}],""Mode"":""Reverse"",""Seconds"":0.45}}}");
                await Call(@"{""name"":""left_position""}");
                await Call(@"{""name"":""right_position""}");
                await Call(@"{""name"":""left_distance"",""arguments"":{""other"":""right""}}");
            }
            catch (Exception e) { if (this) Debug.LogException(e); }
        }

        private async Task Call(string request)
        {
            if (!this || !_center) return;
            string reply = await _center.InvokeAsync(request);
            if (!this) return;
            Debug.Log($"[TwoMarkers] {request} → {reply}");
            if (!(bool)JObject.Parse(reply)["success"]) throw new InvalidOperationException(reply);
        }
    }
}
