Shader "VirtualGuidance/ClearMuseumGlass"
{
    Properties
    {
        _Color ("玻璃吸收色", Color) = (0.02,0.03,0.035,0.008)
        _SpecColor ("正视反射率", Color) = (0.06,0.06,0.06,1)
        _Glossiness ("表面光洁度", Range(0,1)) = 0.97
        _ReflectionStrength ("环境反射强度", Range(0,2)) = 1
        [Toggle] _GlossyReflections ("启用环境反射", Float) = 1
        [NoScaleOffset] _EnvironmentCube ("展区反射环境", Cube) = "black" {}
        [HideInInspector] _EnvironmentDecode ("HDR 解码参数", Vector) = (1,1,0,0)
        [HideInInspector] _ProbePosition ("反射环境中心", Vector) = (0,0,0,1)
        [HideInInspector] _ProbeBoxMin ("空间边界最小值", Vector) = (-1,-1,-1,0)
        [HideInInspector] _ProbeBoxMax ("空间边界最大值", Vector) = (1,1,1,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Blend One OneMinusSrcAlpha
        ZWrite Off
        Cull Back
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "UnityStandardUtils.cginc"
            struct Input { float4 vertex : POSITION; float3 normal : NORMAL; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output
            {
                float4 position : SV_POSITION;
                float3 worldPosition : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            float4 _Color, _SpecColor;
            UNITY_DECLARE_TEXCUBE(_EnvironmentCube);
            float4 _EnvironmentDecode, _ProbePosition, _ProbeBoxMin, _ProbeBoxMax;
            half _Glossiness, _ReflectionStrength, _GlossyReflections;
            Output vert(Input v)
            {
                Output o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(Output,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position=UnityObjectToClipPos(v.vertex);
                o.worldPosition=mul(unity_ObjectToWorld,v.vertex).xyz;
                o.worldNormal=UnityObjectToWorldNormal(v.normal);
                return o;
            }
            float4 frag(Output i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 view=normalize(UnityWorldSpaceViewDir(i.worldPosition));
                float3 normal=normalize(i.worldNormal);
                float3 ray=reflect(-view,normal);
                // 展柜固定在展区内，显式使用该展区的环境与盒投影参数。
                float3 direction=BoxProjectedCubemapDirection(ray,i.worldPosition,_ProbePosition,_ProbeBoxMin,_ProbeBoxMax);
                // 与 Unity 预滤波环境的粗糙度映射一致，软化过锐的倒影边缘。
                half roughness=1-_Glossiness;
                half mip=roughness*(1.7-.7*roughness)*6;
                half3 environment=DecodeHDR(UNITY_SAMPLE_TEXCUBE_LOD(_EnvironmentCube,direction,mip),_EnvironmentDecode);
                // 菲涅耳反射随双眼各自的视线计算，不把固定高光绘进透明贴图。
                half grazing=pow(1-saturate(dot(normal,view)),5);
                half3 fresnel=(_SpecColor.rgb+(1-_SpecColor.rgb)*grazing)*_GlossyReflections;
                half opacity=saturate(max(fresnel.r,max(fresnel.g,fresnel.b))+_Color.a);
                half3 reflected=environment*fresnel*_ReflectionStrength;
                return float4(reflected+_Color.rgb*_Color.a,opacity);
            }
            ENDCG
        }
    }
    FallBack "Standard (Specular setup)"
}
