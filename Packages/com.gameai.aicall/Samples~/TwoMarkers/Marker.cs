using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using GameAI.Calls;
using UnityEngine;

namespace AICallSamples
{
    public sealed class Marker : MonoBehaviour
    {
        public enum PathMode { Forward, Reverse }

        [Serializable]
        public sealed class Route
        {
            public List<Vector3> Points;
            public PathMode Mode;
            [AIParam("每段移动秒数", Min = 0.05, Max = 2)]
            public float Seconds;
        }

        [AICall("按坐标列表依次移动，等待移动完成", Name = "move")]
        private IEnumerator Move(Route route)
        {
            if (route.Points.Count > 4)
                throw new AICallException("INVALID_ARGUMENT", "最多允许 4 个坐标", "route.Points");
            if (route.Mode == PathMode.Reverse) route.Points.Reverse();
            foreach (var point in route.Points)
            {
                var start = transform.position;
                float elapsed = 0;
                while (elapsed < route.Seconds)
                {
                    elapsed += Time.unscaledDeltaTime;
                    transform.position = Vector3.Lerp(start, point, elapsed / route.Seconds);
                    yield return null;
                }
            }
        }

        [AICall("在下一帧读取位置", Name = "position", ReadOnly = true)]
        private async Task<Vector3> Position()
        {
            await Task.Yield();
            return transform.position;
        }

        [AICall("测量到另一标记的距离", Name = "distance", ReadOnly = true)]
        private float Distance([AIParam("另一个标记的对象 ID")] Marker other) =>
            Vector3.Distance(transform.position, other.transform.position);

        private void OnDestroy()
        {
            if (AICallCenter.Instance != null) AICallCenter.Instance.Unregister(this);
        }
    }
}
