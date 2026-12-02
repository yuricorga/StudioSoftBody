using System;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    // Visual skin contact only. The movement motor never reads a skin shell,
    // spring capacity, or deformation failure as permission to stop the actor.
    internal sealed class C2SkinContact : IDisposable
    {
        readonly C2SoftMeshContact mesh;
        C2Environment world;
        internal bool Enabled=true;
        internal float Softness=.8f,MaxCompression=.75f;
        internal float SoftStrength=.8f,FirmStrength=.35f;
        internal C2SkinContact(OCIChar actor,Transform skeleton,Transform guide,Transform chest,float leg)
        {mesh=new C2SoftMeshContact(actor,skeleton,guide,chest,leg);}
        internal string Line {get{return "Skin: "+(Enabled?mesh.Line:"deformation off");}}
        internal string Summary {get{return Enabled?mesh.Summary:"Body deformation is off.";}}
        internal string DiagnosticLine {get{return mesh.DiagnosticLine;}}
        internal string PerformanceJson(){return mesh.PerformanceJson();}
        internal C2DeformationDebugFrame InspectionFrame {get{return mesh.InspectionFrame;}}
        internal void ReloadBakedMesh(){mesh.SetBackendFactory(C2NativeRuntime.CreateFactory());}
        internal void RestartInspection(){mesh.ResetEnvironment();}
        internal void SetDiagnosticOptions(bool enabled,bool paused,int stepRequest,bool showMesh,bool showPins,bool showColliders)
        {mesh.SetDiagnosticOptions(enabled,paused,stepRequest,showMesh,showPins,showColliders);}
        // Research opt-in only. The unchanged constructor leaves the factory null.
        internal void SetBackendFactory(IC2DeformationFactory factory){mesh.SetBackendFactory(factory);}
        internal void SetEnvironment(C2Environment environment)
        {
            if(!ReferenceEquals(world,environment))mesh.ResetEnvironment();
            world=environment;
        }
        internal void SetRegionStrength(C2TissueProfiles.Region region,float value)
        {mesh.SetRegionStrength(region,value);}
        internal void SetCageSettings(bool enabled,float softness,float volumeRetention,float damping)
        {mesh.SetCageSettings(enabled,Mathf.Clamp01(softness),Mathf.Clamp01(volumeRetention),Mathf.Clamp01(damping));}
        internal void ApplySoftPose(float dt)
        {
            mesh.SetRegionSettings(Mathf.Clamp01(SoftStrength),Mathf.Clamp01(FirmStrength));
            mesh.Apply(Enabled?world:null,dt,Mathf.Clamp01(Softness),Mathf.Clamp(MaxCompression,.1f,.9f));
        }
        internal bool PrepareGlobalFrame(float dt,long cohort,double time,int slot,int actorId)
        {
            mesh.SetRegionSettings(Mathf.Clamp01(SoftStrength),Mathf.Clamp01(FirmStrength));
            return mesh.PrepareGlobalFrame(Enabled?world:null,dt,Mathf.Clamp01(Softness),Mathf.Clamp(MaxCompression,.1f,.9f),cohort,time,slot,actorId);
        }
        internal bool CaptureGlobalNative(){return mesh.CaptureGlobalNative();}
        internal bool RegisterGlobalCapture(int slot,int actorId,bool requireDomain)
        {return mesh.RegisterGlobalCapture(slot,actorId,requireDomain);}
        internal void CaptureGlobalContacts(){mesh.CaptureGlobalContacts();}
        internal void ConsumeGlobalResults(){mesh.ConsumeGlobalResults();}
        internal long PendingGlobalCohort {get{return mesh.PendingGlobalCohort;}}
        internal bool GlobalDisplayExpired {get{return mesh.GlobalDisplayExpired;}}
        internal bool GlobalDisplayInvalid {get{return mesh.GlobalDisplayInvalid;}}
        internal bool GlobalEmpty {get{return mesh.GlobalEmpty;}}
        internal bool PeerSurface(out float[] vertices,out int[] triangles){return mesh.PeerSurface(out vertices,out triangles);}
        internal void SetPeerSurfaces(System.Collections.Generic.List<float[]> vertices,System.Collections.Generic.List<int[]> triangles){mesh.SetPeerSurfaces(vertices,triangles);}
        internal bool NoBreastBody {get{return mesh.NoBreastBody;}}
        internal bool GlobalSettled {get{return mesh.GlobalSettled;}}
        internal void AcceptSettled(){mesh.AcceptSettled();}
        internal object PrepareGlobalPublication(long sequence){return mesh.PrepareGlobalPublication(sequence);}
        internal void CommitGlobalPublication(object token){mesh.CommitGlobalPublication(token);}
        internal void AcceptGlobalPublication(object token){mesh.AcceptGlobalPublication(token);}
        internal void RollbackGlobalPublication(object token){mesh.RollbackGlobalPublication(token);}
        internal void RestoreGlobalDisplay(string reason){mesh.RestoreGlobalDisplay(reason);}
        internal void HoldGlobalDisplay(string reason){mesh.HoldGlobalDisplay(reason);}
        internal void SubmitGlobalFrame(){mesh.SubmitGlobalFrame();}
        internal void FinishGlobalFrame(){mesh.FinishGlobalFrame();}
        public void Dispose(){mesh.Dispose();world=null;}
    }
}
