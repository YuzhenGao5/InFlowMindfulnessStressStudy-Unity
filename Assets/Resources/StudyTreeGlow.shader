Shader "InFlow/Study Tree Glow"
{
    Properties
    {
        _Color ("Tissue tint", Color) = (1, 1, 1, 1)
        _VeinColor ("Gold vein tint", Color) = (1, .74, .33, 1)
        _VeinCenter ("Local light center", Vector) = (0, 0, 0, 0)
        _VeinLevel ("Vein light output", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Back
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            half4 _Color;
            half4 _VeinColor;
            float4 _VeinCenter;
            half _VeinLevel;

            struct Attributes
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
                half4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 worldPosition : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float2 localPosition : TEXCOORD2;
                half4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_OUTPUT(Varyings, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(input.position);
                output.worldPosition = mul(unity_ObjectToWorld, input.position).xyz;
                output.normal = UnityObjectToWorldNormal(input.normal);
                output.localPosition = input.position.xy;
                output.color = input.color * _Color;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half3 view = normalize(UnityWorldSpaceViewDir(input.worldPosition));
                half rim = 1 - saturate(abs(dot(normalize(input.normal), view)));

                half glow = .66 + .34 * rim;
                half opacity = input.color.a * glow;
                float2 offset = abs(input.localPosition - _VeinCenter.xy);
                half heightBand = 1 - smoothstep(.14, .78, offset.y);
                half branchReach = 1 - smoothstep(.42, 2.15, offset.x);
                half veinLight = _VeinLevel * heightBand * branchReach;
                half3 tissue = lerp(input.color.rgb * glow, _VeinColor.rgb, veinLight);
                return half4(tissue * opacity, opacity);
            }
            ENDCG
        }
    }
    FallBack Off
}
