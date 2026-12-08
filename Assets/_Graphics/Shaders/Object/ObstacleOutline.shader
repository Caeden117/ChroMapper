Shader "ChroMapper/Object/Obstacle Outline"
{
    // Preview walls deform the native beam mesh; editor and Chroma geometry use cube face strips.
    // Editor MPBs write the instanced _Color, _WorldScale, _SizeParams, _Cutout, and _CutoutTexOffset inputs.
    // CM_PREVIEW_MODE applies native height fog. BLOOM_FOG selects the bloom pre-pass target instead of fixed gray.
    Properties
    {
        _FogStartOffset ("Fog Start Offset", Float) = 1
        _FogScale ("Fog Scale", Float) = 1
        _FogHeightScale ("Fog Height Scale", Float) = 1
        _FogHeightOffset ("Fog Height Offset", Float) = 0

        [Space]
        [Enum(UnityEngine.Rendering.CullMode)] _CullMode ("Cull Mode", Float) = 0

        [Space]
        [KeywordEnum(None, MainEffect, Always)] _WhiteBoostType ("Bloom Type", Float) = 1

        [Space]
        [Toggle(CUTOUT)] _EnableCutout ("Enable Cutout", Float) = 0
        _CutoutTexScale ("Cutout Texture Scale", Float) = 1

        [Header(Rendering)]
        [Enum(UnityEngine.Rendering.BlendMode)] _BlendSrcFactor ("Foreground Factor", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _BlendDstFactor ("Background Factor", Float) = 0
        [Enum(UnityEngine.Rendering.BlendMode)] _BlendSrcFactorA ("Foreground Alpha Factor", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _BlendDstFactorA ("Background Alpha Factor", Float) = 0
        [Enum(UnityEngine.Rendering.CompareFunction)] _ZTest ("Z Test", Float) = 4
        [Toggle] _ZWrite ("Z Write", Float) = 1

        [Space]
        // ChroMapper compatibility. ObstacleContainer and ObjectAnimator write these through an MPB.
        _Color ("Color", Color) = (0.5, 0, 0, 1)
        _WorldScale ("World Scale", Vector) = (1, 1, 1, 1)
        _Cutout ("Cutout", Range(0, 1)) = 0
        _CutoutTexOffset ("Cutout Texture Offset", Vector) = (0, 0, 0, 0)
        _SizeParams ("Size Params", Vector) = (0.5, 0.5, 0.5, 0.025)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Geometry+3"
            "RenderType" = "Opaque"
        }

        Blend [_BlendSrcFactor] [_BlendDstFactor], [_BlendSrcFactorA] [_BlendDstFactorA]
        Cull [_CullMode]
        ZTest [_ZTest]
        ZWrite [_ZWrite]

        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #pragma shader_feature_local_fragment CUTOUT
            #pragma shader_feature_local_fragment CM_EDITOR_WALL
            #pragma shader_feature_local_fragment _ _WHITEBOOSTTYPE_MAINEFFECT _WHITEBOOSTTYPE_ALWAYS
            #pragma shader_feature_local _ CM_NATIVE_WALL_FRAME
            #pragma multi_compile _ POST_BLOOM

            #pragma multi_compile_fragment _ BLOOM_FOG
            #pragma multi_compile_fragment _ CM_PREVIEW_MODE

            #include "UnityCG.cginc"
            #include "../ShaderLibrary/Families/BloomFogComposition.hlsl"
            #include "../ShaderLibrary/Common/Bloom.hlsl"
            #include "../ShaderLibrary/Core/Tonemapping.hlsl"
            #include "../ShaderLibrary/Cutout.hlsl"

            sampler3D _CutoutTex;
            float _CutoutTexScale;

            float _FogStartOffset;
            float _FogScale;
            float _FogHeightOffset;
            float _FogHeightScale;
            float _MainAlpha;

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Color)
                UNITY_DEFINE_INSTANCED_PROP(float4, _WorldScale)
                UNITY_DEFINE_INSTANCED_PROP(float4, _SizeParams)
                UNITY_DEFINE_INSTANCED_PROP(float, _Cutout)
                UNITY_DEFINE_INSTANCED_PROP(float4, _CutoutTexOffset)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                #if !defined(CM_NATIVE_WALL_FRAME)
                float3 normal : TEXCOORD0;
                float2 uv : TEXCOORD1;
                #endif
                float3 worldPos : TEXCOORD2;
                float4 screenPos : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                UNITY_TRANSFER_INSTANCE_ID(v, o);

                float4 vertex = v.vertex;
                #if defined(CM_NATIVE_WALL_FRAME)
                // The imported beam mesh spans -1..1; the wall transform uses full dimensions.
                float3 sides = sign(vertex.xyz);
                float3 scale = abs(UNITY_ACCESS_INSTANCED_PROP(Props, _WorldScale).xyz);
                float edge = UNITY_ACCESS_INSTANCED_PROP(Props, _SizeParams).w;
                vertex.xyz = sides * 0.5 + (vertex.xyz - sides) * (2.0 * edge / max(scale, 0.0001));
                #else
                o.normal = v.normal;
                o.uv = v.uv;
                #endif
                o.pos = UnityObjectToClipPos(vertex);
                o.worldPos = mul(unity_ObjectToWorld, vertex).xyz;
                o.screenPos = ComputeScreenPosCustom(o.pos);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                #if !defined(CM_NATIVE_WALL_FRAME)
                float4 worldScale = abs(UNITY_ACCESS_INSTANCED_PROP(Props, _WorldScale));
                float2 faceScale;
                if (abs(i.normal.x) > 0.5)
                    faceScale = worldScale.zy;
                else if (abs(i.normal.y) > 0.5)
                    faceScale = worldScale.xz;
                else
                    faceScale = worldScale.xy;

                // Preserve the existing cube-mesh frame construction while exposing the HD contract.
                float4 sizeParams = UNITY_ACCESS_INSTANCED_PROP(Props, _SizeParams);
                // The source half edge width equals the outer-face strip width on this cube.
                float frameWidth = max(sizeParams.w, 0.0001);
                float2 distanceFromEdge = 0.5 - abs(0.5 - i.uv);
                clip(frameWidth - min(distanceFromEdge.x * faceScale.x,
                                      distanceFromEdge.y * faceScale.y));
                #endif

                float cutout = UNITY_ACCESS_INSTANCED_PROP(Props, _Cutout);
                float4 cutoutTexOffset = UNITY_ACCESS_INSTANCED_PROP(Props, _CutoutTexOffset);
                #if defined(CUTOUT)
                float3 objectOrigin = unity_ObjectToWorld._m03_m13_m23;
                float3 cutoutPosition = CalculateObjectSpaceCutoutPosition(
                    i.worldPos, objectOrigin, cutoutTexOffset.xyz, _CutoutTexScale);
                float cutoutNoise = tex3D(_CutoutTex, cutoutPosition).a;
                ApplyCutoutNoise(cutoutNoise, cutout);
                #endif

                float4 color = UNITY_ACCESS_INSTANCED_PROP(Props, _Color);

                // Editor opacity controls RGB blending. Its material preserves the separate bloom-alpha channel.
                #if defined(CM_EDITOR_WALL)
                color.a = _MainAlpha;
                return ApplyAcesTonemapping(color);
                #elif !defined(CM_PREVIEW_MODE)
                color.a = 0;
                #else
                // ParametricBoxFrameHD stores bloom intensity in twice the color alpha.
                color.a *= 2;
                #endif

                #if defined(CM_PREVIEW_MODE)
                #if defined(BLOOM_FOG)
                color = ApplyBloomHeightFog(color, i.screenPos, i.worldPos, _FogStartOffset, _FogScale,
                                            _FogHeightOffset, _FogHeightScale);
                #else
                // The native no-bloom-fog route still fades toward gray by height.
                float heightFog = 1 - CalculateCustomHeightFogFactor(i.worldPos, _FogHeightOffset,
                                                                     _FogHeightScale);
                color = heightFog * (float4(0.1, 0.1, 0.1, 0) - color) + color;
                #endif
                #endif

                #if defined(_WHITEBOOSTTYPE_ALWAYS) || (defined(_WHITEBOOSTTYPE_MAINEFFECT) && !defined(POST_BLOOM))
                // ParametricBoxFrameHD keeps base RGB unpremultiplied and uses
                // twice the color alpha as its white-boost input.
                color.rgb = CalculateBloomComposition(color.rgb, 1, color.a, 1,
                                                      _BaseColorBoost,
                                                      _BaseColorBoostThreshold);
                #elif defined(_WHITEBOOSTTYPE_MAINEFFECT)
                // POST_BLOOM on mirrors MAIN_EFFECT_ENABLED: the white boost is
                // omitted and the unpremultiplied frame color is preserved.
                #endif

                return color;
            }
            ENDHLSL
        }
    }
}
