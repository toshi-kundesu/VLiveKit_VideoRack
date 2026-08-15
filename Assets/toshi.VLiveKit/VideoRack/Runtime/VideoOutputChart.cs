using System;
using System.Collections.Generic;
using UnityEngine;

namespace VLiveKit.VideoRack
{
    [CreateAssetMenu(
        fileName = "VideoOutputChart",
        menuName = "VLiveKit/VideoRack/Video Output Chart")]
    public sealed class VideoOutputChart : ScriptableObject
    {
        [SerializeField] private Vector2Int canvasSize = new Vector2Int(1920, 1080);
        [SerializeField] private CoordinateOrigin coordinateOrigin = CoordinateOrigin.TopLeft;
        [SerializeField] private List<Region> regions = new List<Region>();

        public Vector2Int CanvasSize => new Vector2Int(Mathf.Max(1, canvasSize.x), Mathf.Max(1, canvasSize.y));
        public CoordinateOrigin Origin => coordinateOrigin;
        public IReadOnlyList<Region> Regions => regions;
        public int Count => regions != null ? regions.Count : 0;

        public bool TryGetRegion(int index, out Region region)
        {
            if (regions != null && index >= 0 && index < regions.Count)
            {
                region = regions[index];
                return true;
            }

            region = default;
            return false;
        }

        public bool TryFindRegion(string regionName, out Region region)
        {
            if (regions == null || string.IsNullOrWhiteSpace(regionName))
            {
                region = default;
                return false;
            }

            for (var i = 0; i < regions.Count; i++)
            {
                if (string.Equals(regions[i].Name, regionName, StringComparison.Ordinal))
                {
                    region = regions[i];
                    return true;
                }
            }

            for (var i = 0; i < regions.Count; i++)
            {
                if (string.Equals(regions[i].Name, regionName, StringComparison.OrdinalIgnoreCase))
                {
                    region = regions[i];
                    return true;
                }
            }

            region = default;
            return false;
        }

        public bool TryGetNormalizedUvRect(string regionName, out Rect uvRect)
        {
            if (!TryFindRegion(regionName, out var region))
            {
                uvRect = default;
                return false;
            }

            return TryGetNormalizedUvRect(region, out uvRect);
        }

        public bool TryGetNormalizedUvRect(Region region, out Rect uvRect)
        {
            var canvas = CanvasSize;
            var pixelRect = ClampToCanvas(region.SourceRect, canvas);
            if (pixelRect.width <= 0 || pixelRect.height <= 0)
            {
                uvRect = default;
                return false;
            }

            var x = pixelRect.x / (float)canvas.x;
            var y = coordinateOrigin == CoordinateOrigin.TopLeft
                ? (canvas.y - pixelRect.y - pixelRect.height) / (float)canvas.y
                : pixelRect.y / (float)canvas.y;
            var width = pixelRect.width / (float)canvas.x;
            var height = pixelRect.height / (float)canvas.y;

            uvRect = new Rect(x, y, width, height);
            return true;
        }

        private void OnValidate()
        {
            canvasSize.x = Mathf.Max(1, canvasSize.x);
            canvasSize.y = Mathf.Max(1, canvasSize.y);
        }

        private static RectInt ClampToCanvas(RectInt rect, Vector2Int canvas)
        {
            var x = Mathf.Clamp(rect.x, 0, canvas.x);
            var y = Mathf.Clamp(rect.y, 0, canvas.y);
            var width = Mathf.Clamp(rect.width, 0, canvas.x - x);
            var height = Mathf.Clamp(rect.height, 0, canvas.y - y);
            return new RectInt(x, y, width, height);
        }

        public enum CoordinateOrigin
        {
            TopLeft,
            BottomLeft
        }

        [Serializable]
        public struct Region
        {
            [SerializeField] private string name;
            [SerializeField] private RectInt sourceRect;
            [SerializeField] private Vector2Int preferredOutputSize;

            public string Name => name;
            public RectInt SourceRect => sourceRect;
            public Vector2Int PreferredOutputSize => preferredOutputSize;

            public Region(string name, RectInt sourceRect, Vector2Int preferredOutputSize)
            {
                this.name = name;
                this.sourceRect = sourceRect;
                this.preferredOutputSize = preferredOutputSize;
            }
        }
    }
}
