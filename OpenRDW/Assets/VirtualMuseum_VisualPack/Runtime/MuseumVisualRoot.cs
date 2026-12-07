using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VirtualMuseum.SceneObjects
{
    /// <summary>
    /// 仅恢复展厅预制体自身的烘焙贴图和玻璃反射，不包含 XR、导览交互或业务系统。
    /// </summary>
    [ExecuteAlways]
    public sealed class MuseumVisualRoot : MonoBehaviour
    {
        [Header("本预制体的视觉数据")]
        [Tooltip("追加本包烘焙贴图并恢复物体绑定，不清空场景已有贴图。")]
        [SerializeField] private bool restoreBakedLighting=true;
        [Tooltip("按当前设备纹理格式恢复玻璃反射参数。")]
        [SerializeField] private bool restoreGlassReflections=true;
        [SerializeField,HideInInspector] private Texture2D[] colors,directions,shadowMasks;
        [SerializeField,HideInInspector] private Renderer[] bakedRenderers;
        [SerializeField,HideInInspector] private int[] mapIndices;
        [SerializeField,HideInInspector] private Vector4[] scaleOffsets;
        [SerializeField,HideInInspector] private MeshRenderer[] glassRenderers;
        [SerializeField,HideInInspector] private ReflectionProbe[] reflectionProbes;
        [SerializeField,HideInInspector] private Light[] mixedLights;
        [SerializeField,HideInInspector] private int[] mixedOcclusionChannels,mixedProbeIndices,mixedModes;

        private void OnEnable()
        {
            // 场景载入期间 OnEnable 可能先于光照数据就绪，完成事件中再恢复一次。
            SceneManager.sceneLoaded+=OnSceneLoaded;
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened+=OnEditorSceneOpened;
#endif
            RestoreVisuals();
        }

        private void OnDisable()
        {
            SceneManager.sceneLoaded-=OnSceneLoaded;
#if UNITY_EDITOR
            UnityEditor.SceneManagement.EditorSceneManager.sceneOpened-=OnEditorSceneOpened;
#endif
        }

        private void Start(){RestoreVisuals();}

        private void OnSceneLoaded(Scene scene,LoadSceneMode mode)
        {if(scene==gameObject.scene)RestoreVisuals();}

#if UNITY_EDITOR
        private void OnEditorSceneOpened(Scene scene,UnityEditor.SceneManagement.OpenSceneMode mode)
        {if(scene==gameObject.scene)RestoreVisuals();}
#endif

        /// <summary>
        /// 恢复本物体的光照和反射；可在导入后或重新启用物体时调用。
        /// </summary>
        [ContextMenu("恢复本物体光照与反射")]
        public void RestoreVisuals()
        {
            if(!gameObject.scene.IsValid()||!gameObject.scene.isLoaded)return;
            if(restoreBakedLighting)RestoreMaps();
            if(restoreGlassReflections)RestoreReflections();
        }

        private void RestoreMaps()
        {
            if(colors==null||colors.Length==0||bakedRenderers==null||mapIndices==null||scaleOffsets==null)return;
            var maps=new List<LightmapData>(LightmapSettings.lightmaps??Array.Empty<LightmapData>());
            if(maps.Count==0)LightmapSettings.lightmapsMode=LightmapsMode.CombinedDirectional;
            var indices=new int[colors.Length];
            for(int i=0;i<colors.Length;i++)
            {
                var direction=directions!=null&&i<directions.Length?directions[i]:null;
                var mask=shadowMasks!=null&&i<shadowMasks.Length?shadowMasks[i]:null;
                int found=maps.FindIndex(m=>m.lightmapColor==colors[i]&&m.lightmapDir==direction&&m.shadowMask==mask);
                if(found<0){found=maps.Count;maps.Add(new LightmapData{lightmapColor=colors[i],lightmapDir=direction,shadowMask=mask});}
                indices[i]=found;
            }
            LightmapSettings.lightmaps=maps.ToArray();
            // 预制体不携带场景 LightingData，单独恢复混合灯的 Shadowmask 通道。
            if(mixedLights!=null&&mixedOcclusionChannels!=null&&mixedProbeIndices!=null&&mixedModes!=null)
                for(int i=0;i<mixedLights.Length&&i<mixedOcclusionChannels.Length&&i<mixedProbeIndices.Length&&i<mixedModes.Length;i++)
                    if(mixedLights[i]!=null)mixedLights[i].bakingOutput=new LightBakingOutput{isBaked=true,lightmapBakeType=LightmapBakeType.Mixed,
                        mixedLightingMode=(MixedLightingMode)mixedModes[i],occlusionMaskChannel=mixedOcclusionChannels[i],probeOcclusionLightIndex=mixedProbeIndices[i]};
            int count=Math.Min(bakedRenderers.Length,Math.Min(mapIndices.Length,scaleOffsets.Length));
            // 用导入场景中的新索引恢复绑定，保留接收项目原有光照数据。
            for(int i=0;i<count;i++)if(bakedRenderers[i]!=null&&mapIndices[i]>=0&&mapIndices[i]<indices.Length)
            {bakedRenderers[i].lightmapIndex=indices[mapIndices[i]];bakedRenderers[i].lightmapScaleOffset=scaleOffsets[i];}
        }

        private void RestoreReflections()
        {
            if(glassRenderers==null||reflectionProbes==null)return;
            var block=new MaterialPropertyBlock();int count=Math.Min(glassRenderers.Length,reflectionProbes.Length);
            for(int i=0;i<count;i++)
            {
                var renderer=glassRenderers[i];var probe=reflectionProbes[i];if(renderer==null||probe==null||probe.texture==null)continue;
                renderer.GetPropertyBlock(block);block.SetTexture("_EnvironmentCube",probe.texture);block.SetVector("_EnvironmentDecode",probe.textureHDRDecodeValues);
                var p=probe.transform.position;block.SetVector("_ProbePosition",new Vector4(p.x,p.y,p.z,1));
                block.SetVector("_ProbeBoxMin",probe.bounds.min);block.SetVector("_ProbeBoxMax",probe.bounds.max);renderer.SetPropertyBlock(block);block.Clear();
            }
        }
    }
}
