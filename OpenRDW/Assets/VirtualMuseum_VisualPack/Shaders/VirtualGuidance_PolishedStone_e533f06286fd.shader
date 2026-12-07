Shader "VirtualGuidance/PolishedStone"
{
    Properties
    {
        _Color ("石材色调", Color) = (0.68,0.65,0.59,1)
        _MainTex ("石材纹理", 2D) = "white" {}
        [Normal] _BumpMap ("细微法线", 2D) = "bump" {}
        _BumpScale ("法线强度", Range(0,1)) = 0.22
        _GlossMap ("光泽分布（A）", 2D) = "white" {}
        _Smoothness ("光泽倍率", Range(0,1)) = 1
        _TileSize ("石材砖宽（米）", Float) = 1.35
        _GroutWidth ("拼缝半宽（米）", Float) = 0.002
        _Specular ("表面反射率", Range(0.02,0.1)) = 0.055
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 300
        CGPROGRAM
        #pragma surface surf StandardSpecular fullforwardshadows addshadow
        #pragma target 3.0
        #include "UnityStandardUtils.cginc"
        sampler2D _MainTex, _BumpMap, _GlossMap;
        fixed4 _Color;
        half _BumpScale, _Smoothness, _Specular;
        float _TileSize, _GroutWidth;
        struct Input { float3 worldPos; };
        void surf(Input i, inout SurfaceOutputStandardSpecular o)
        {
            // 按世界米制铺贴，避免大地板和圆厅的纹路被拉伸。
            float2 uv=i.worldPos.xz/max(_TileSize,0.1);
            float2 cell=frac(uv);
            float edge=min(min(cell.x,1-cell.x),min(cell.y,1-cell.y))*_TileSize;
            float footprint=max(fwidth(i.worldPos.x),fwidth(i.worldPos.z));
            float seam=_GroutWidth>0?smoothstep(_GroutWidth,_GroutWidth+max(footprint*.5,0.0001),edge):1;
            o.Albedo=tex2D(_MainTex,uv).rgb*_Color.rgb*lerp(.52,1,seam);
            o.Normal=UnpackScaleNormal(tex2D(_BumpMap,uv),_BumpScale);
            o.Specular=_Specular;
            o.Smoothness=tex2D(_GlossMap,uv).a*_Smoothness*lerp(.5,1,seam);
            o.Occlusion=lerp(.82,1,seam);
            o.Alpha=1;
        }
        ENDCG
    }
    FallBack "Standard (Specular setup)"
}
