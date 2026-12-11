Shader "VirtualGuidance/OpalDiffuser"
{
    Properties
    {
        _Color ("罩体散射色", Color) = (1,0.87,0.63,1)
        [HDR] _EmissionColor ("发光颜色与强度", Color) = (6,4.5,2.8,1)
        _FrostMap ("微细磨砂纹理", 2D) = "gray" {}
        _FrostStrength ("磨砂明暗幅度", Range(0,0.1)) = 0.02
        _DiffusionEdge ("边缘透光率", Range(0.2,1)) = 0.64
        [Toggle] _RadialProfile ("圆管轴向修正", Float) = 0
        [HideInInspector] _WorldProfileAxis ("圆管世界轴向", Vector) = (1,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct Input { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output
            {
                float4 position : SV_POSITION;
                float3 worldPosition : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float2 uv : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            sampler2D _FrostMap;
            float4 _FrostMap_ST, _Color, _EmissionColor, _WorldProfileAxis;
            half _FrostStrength, _DiffusionEdge, _RadialProfile;
            Output vert(Input v)
            {
                Output o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(Output,o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position=UnityObjectToClipPos(v.vertex);
                o.worldPosition=mul(unity_ObjectToWorld,v.vertex).xyz;
                o.worldNormal=UnityObjectToWorldNormal(v.normal);
                o.uv=TRANSFORM_TEX(v.uv,_FrostMap);
                return o;
            }
            float4 frag(Output i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 view=normalize(UnityWorldSpaceViewDir(i.worldPosition));
                // 静态灯管的世界轴向由场景流程保存，不依赖合批后的物体矩阵。
                float3 axis=normalize(_WorldProfileAxis.xyz);
                float3 radial=view-axis*dot(view,axis);
                float3 profileView=normalize(lerp(view,radial,_RadialProfile)+float3(0.00001,0.00001,0.00001));
                half facing=saturate(dot(normalize(i.worldNormal),profileView));
                // 圆弧边缘的散射光程较长，形成柔和的明暗过渡，而非整片纯白。
                half profile=lerp(_DiffusionEdge,1,pow(facing,.65));
                half grain=1+(tex2D(_FrostMap,i.uv).r-.5)*_FrostStrength;
                half3 tint=lerp(half3(1,1,1),_Color.rgb,.06);
                return float4(_EmissionColor.rgb*profile*grain*tint,1);
            }
            ENDCG
        }
    }
    FallBack "Unlit/Color"
}
