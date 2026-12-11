Shader "VirtualMuseum/SceneObjects/BakedLabel"
{
    Properties
    {
        _MainTex ("静态字形图集", 2D) = "white" {}
        [HDR] _FaceColor ("标牌颜色", Color) = (4.5,4.2,3.6,1)
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            struct Input { float4 vertex:POSITION; float2 uv:TEXCOORD0; fixed4 color:COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output { float4 position:SV_POSITION; float2 uv:TEXCOORD0; fixed4 color:COLOR; UNITY_VERTEX_OUTPUT_STEREO };
            sampler2D _MainTex;float4 _FaceColor;
            Output vert(Input v)
            {
                Output o;UNITY_SETUP_INSTANCE_ID(v);UNITY_INITIALIZE_OUTPUT(Output,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.position=UnityObjectToClipPos(v.vertex);o.uv=v.uv;o.color=v.color;return o;
            }
            float4 frag(Output i):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float d=tex2D(_MainTex,i.uv).a;float width=max(fwidth(d)*.75,.001);
                return float4(_FaceColor.rgb*i.color.rgb,smoothstep(.5-width,.5+width,d)*i.color.a*_FaceColor.a);
            }
            ENDCG
        }
    }
}
