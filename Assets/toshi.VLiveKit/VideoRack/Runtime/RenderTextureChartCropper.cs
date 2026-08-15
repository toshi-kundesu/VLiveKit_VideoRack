using System;
using System.Collections.Generic;
using UnityEngine;

namespace VLiveKit.VideoRack
{
    [ExecuteAlways]
    [AddComponentMenu("VLiveKit/VideoRack/Render Texture Chart Cropper")]
    public sealed class RenderTextureChartCropper : MonoBehaviour
    {
        private const string ShaderName = "Hidden/VLiveKit/VideoRack/RenderTextureCrop";

        private static readonly int CropScaleOffsetId = Shader.PropertyToID("_CropScaleOffset");
        private static readonly int FlipYId = Shader.PropertyToID("_FlipY");

        [SerializeField] private Texture sourceTexture;
        [SerializeField] private VideoOutputChart chart;
        [SerializeField] private List<CropOutput> outputs = new List<CropOutput>();
        [SerializeField] private bool renderInEditMode = true;
        [SerializeField] private bool flipSourceVertically;
        [SerializeField] private bool clearTargetsWhenInvalid = true;
        [SerializeField] private Color clearColor = Color.black;

        private Material cropMaterial;
        private bool missingShaderWarningLogged;

        public Texture SourceTexture
        {
            get => sourceTexture;
            set => sourceTexture = value;
        }

        public VideoOutputChart Chart
        {
            get => chart;
            set => chart = value;
        }

        public IReadOnlyList<CropOutput> Outputs => outputs;

        public bool FlipSourceVertically
        {
            get => flipSourceVertically;
            set => flipSourceVertically = value;
        }

        private void OnEnable()
        {
            EnsureMaterial();
        }

        private void OnDisable()
        {
            DestroyMaterial();
        }

        private void LateUpdate()
        {
            if (!Application.isPlaying && !renderInEditMode)
                return;

            RenderAll();
        }

        [ContextMenu("Render All Crops")]
        public void RenderAll()
        {
            if (sourceTexture == null || chart == null || outputs == null)
            {
                ClearTargetsIfConfigured();
                return;
            }

            EnsureMaterial();
            if (cropMaterial == null)
            {
                ClearTargetsIfConfigured();
                return;
            }

            for (var i = 0; i < outputs.Count; i++)
                RenderOutput(outputs[i]);
        }

        private void RenderOutput(CropOutput output)
        {
            if (output == null || !output.Enabled || output.TargetTexture == null)
                return;

            if (!chart.TryGetNormalizedUvRect(output.RegionName, out var uvRect))
            {
                ClearTargetIfConfigured(output.TargetTexture);
                return;
            }

            cropMaterial.SetVector(CropScaleOffsetId, new Vector4(uvRect.width, uvRect.height, uvRect.x, uvRect.y));
            cropMaterial.SetFloat(FlipYId, flipSourceVertically ? 1f : 0f);
            Graphics.Blit(sourceTexture, output.TargetTexture, cropMaterial, 0);
        }

        private void EnsureMaterial()
        {
            if (cropMaterial != null)
                return;

            var shader = Resources.Load<Shader>("VLiveKitVideoRack/RenderTextureCrop");
            if (shader == null)
                shader = Shader.Find(ShaderName);

            if (shader == null)
            {
                if (!missingShaderWarningLogged)
                {
                    Debug.LogWarning($"VideoRack crop shader was not found: {ShaderName}", this);
                    missingShaderWarningLogged = true;
                }

                return;
            }

            cropMaterial = new Material(shader)
            {
                hideFlags = HideFlags.HideAndDontSave
            };
        }

        private void DestroyMaterial()
        {
            if (cropMaterial == null)
                return;

            if (Application.isPlaying)
                Destroy(cropMaterial);
            else
                DestroyImmediate(cropMaterial);

            cropMaterial = null;
        }

        private void ClearTargetsIfConfigured()
        {
            if (!clearTargetsWhenInvalid || outputs == null)
                return;

            for (var i = 0; i < outputs.Count; i++)
            {
                var output = outputs[i];
                if (output != null && output.TargetTexture != null)
                    ClearTarget(output.TargetTexture);
            }
        }

        private void ClearTargetIfConfigured(RenderTexture target)
        {
            if (clearTargetsWhenInvalid)
                ClearTarget(target);
        }

        private void ClearTarget(RenderTexture target)
        {
            if (target == null)
                return;

            var previous = RenderTexture.active;
            RenderTexture.active = target;
            GL.Clear(true, true, clearColor);
            RenderTexture.active = previous;
        }

        [Serializable]
        public sealed class CropOutput
        {
            [SerializeField] private string regionName;
            [SerializeField] private RenderTexture targetTexture;
            [SerializeField] private bool enabled = true;

            public string RegionName
            {
                get => regionName;
                set => regionName = value;
            }

            public RenderTexture TargetTexture
            {
                get => targetTexture;
                set => targetTexture = value;
            }

            public bool Enabled
            {
                get => enabled;
                set => enabled = value;
            }
        }
    }
}
