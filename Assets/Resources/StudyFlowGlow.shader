Shader "InFlow/Study Flow Glow"
{
    Properties
    {
        _Color ("Light color", Color) = (1, 1, 1, 1)
        _MainTex ("Halo falloff", 2D) = "white" {}
        _Level ("Light output", Range(0, 1)) = 0
        [Enum(Halo, 0, Ripple, 1, Sparks, 2)] _Shape ("Light shape", Float) = 0
        _Progress ("Endpoint progress", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent+20" "RenderType"="Transparent" }
        Pass
        {
            Blend One One
            ColorMask RGB
            Cull Off
            ZWrite Off
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            half4 _Color;
            half _Level;
            half _Shape;
            float _Progress;

            struct Attributes
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_OUTPUT(Varyings, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.position = UnityObjectToClipPos(input.position);
                output.uv = input.uv;
                return output;
            }

            half Ripple(float2 uvPoint, float progress)
            {
                float radius = lerp(.10, .82, smoothstep(0, 1, progress));
                float distanceFromRing = abs(length(uvPoint) - radius);
                half brightEdge = 1 - smoothstep(.010, .032, distanceFromRing);
                half halo = 1 - smoothstep(.014, .074, distanceFromRing);
                half life = smoothstep(0, .16, progress) * (1 - smoothstep(.35, 1, progress));
                return (.68 * brightEdge + .32 * halo) * life;
            }

            half Sparks(float2 uvPoint, float progress)
            {
                half glow = 0;
                [unroll]
                for (int i = 0; i < 12; i++)
                {
                    // The same set of sparks appears at either end of the path.
                    float angle = i * 2.39996;
                    float2 outward = float2(cos(angle), sin(angle));
                    float start = frac(i * .38196) * .25;
                    float life = saturate((progress - start) / (.62 + frac(i * .317) * .13));
                    float speed = .52 + frac(i * .617) * .21;
                    float radius = .12 + speed * (1 - (1 - life) * (1 - life));
                    float2 displacement = uvPoint - outward * radius;
                    float along = dot(displacement, outward);
                    float across = dot(displacement, float2(-outward.y, outward.x));
                    half flare = 1 - smoothstep(.009, .037, length(float2(.69 * along, 1.72 * across)));
                    half brightness = smoothstep(0, .13, life) * (1 - smoothstep(.25, 1, life));
                    glow = max(glow, flare * brightness);
                }
                return glow;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float2 uvPoint = input.uv * 2 - 1;
                half falloff;
                if (_Shape < .5) falloff = tex2D(_MainTex, input.uv).a;
                else if (_Shape < 1.5) falloff = Ripple(uvPoint, _Progress);
                else falloff = Sparks(uvPoint, _Progress);
                return half4(_Color.rgb * (_Level * falloff), 0);
            }
            ENDCG
        }
    }
    FallBack Off
}
