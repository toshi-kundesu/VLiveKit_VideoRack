Shader "Hidden/VLiveKit/VideoRack/RenderTextureCrop"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _CropScaleOffset;
            float _FlipY;

            struct Attributes
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.uv = input.uv;
                return output;
            }

            fixed4 Frag(Varyings input) : SV_Target
            {
                float2 localUv = input.uv;
                if (_FlipY > 0.5)
                    localUv.y = 1.0 - localUv.y;

                float2 uv = localUv * _CropScaleOffset.xy + _CropScaleOffset.zw;
                return tex2D(_MainTex, uv);
            }
            ENDCG
        }
    }
}
