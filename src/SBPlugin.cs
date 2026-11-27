using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using KKAPI.Studio;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    [BepInPlugin(Guid,"Studio Soft Body",Version)]
    [BepInProcess("CharaStudio")]
    [BepInDependency("marco.kkapi")]
    [DefaultExecutionOrder(21000)]
    public sealed class SBPlugin : BaseUnityPlugin
    {
        public const string Guid="org.codex.koikatsu.studiosoftbody",Version="0.3.7";
        internal static SBPlugin Instance;
        ConfigEntry<KeyboardShortcut> shortcut;
        ConfigEntry<bool> panelVisible,diagnosticMode,diagnosticFreeze,diagnosticMesh,diagnosticPins,diagnosticColliders;
        ConfigEntry<float> liveDamping,liveElasticity,liveGravity,liveSupport,liveCoreSupport,liveBulkFreedom;
        ConfigEntry<float> liveWiggleFrequency,liveWiggleDamping,liveWiggleTravel,liveWiggleAngle,liveDeformationLimit;
        ConfigEntry<bool> gentleSeparation,softVolume;
        ConfigEntry<float> propGrip; ConfigEntry<bool> contactOnly, characterCapsules, breastCollision, garmentsFollow;
        ConfigEntry<float> separationGap,separationStrength,skinSoftness,chestMaxCompression,softTissueStrength,firmTissueStrength;
        ConfigEntry<float> squashSoftness,volumeRetention,wobbleDamping;
        ConfigEntry<float>[] skinAreas;
        static readonly string[] AreaNames={"Remaining skin","Breasts","Buttocks","Thighs","Abdomen","Upper arms","Cheeks"};
        SBPanel panel;
        C2SkinContact contact;
        C2Environment world;
        C2MaterialBrush materialBrush;
        OCIChar actor;
        Transform actorRoot;
        sealed class ActiveBody
        {
            internal OCIChar Actor;
            internal Transform Root;
            internal int ActorId,Slot;
            internal C2Environment World;
            internal C2SkinContact Contact;
        }
        readonly List<ActiveBody> bodies=new List<ActiveBody>(2);
        readonly List<C2SkinContact> frameContacts=new List<C2SkinContact>(2);
        C2JointNativeGroup jointGroup;
        long nextCohort,lastPublishedCohort;
        long sceneHostFrames,sceneHostTicks,sceneHostPeakTicks;
        string cohortStatus="No active simulation";
        bool diagnosticPaused,paintMode,paintElasticity,externalHold,closed;
        OCIChar externalHoldActor;
        int diagnosticStepRequest;
        float paintRadius=.04f,paintTarget=.5f,paintStrength=3f;
        string status="Select a character in the Studio workspace, then enable it.",authoringStatus="",holdNote="";
        StreamWriter sessionLog;
        float nextLog,nextRecoveryLog;
        internal bool BlocksPointer {get{return isActiveAndEnabled&&(PaintMode||panel!=null&&panel.PointerBlocked);}}
        internal bool BlocksKeyboard {get{return isActiveAndEnabled&&(PaintMode||panel!=null&&panel.KeyboardBlocked);}}
        internal bool IsActive {get{return bodies.Count>0;}}
        internal int ActiveCount {get{return bodies.Count;}}
        internal OCIChar ActiveCharacter {get{return actor;}}
        internal bool Visible
        {
            get{return panelVisible!=null&&panelVisible.Value;}
            set
            {
                if(panelVisible==null)return;
                if(!value&&panelVisible.Value&&panel!=null)panel.BlockClosingFrame();
                panelVisible.Value=value;
                if(value)OptionalCompanion("FreeCursor",null);else PaintMode=false;
            }
        }
        internal string SelectedName {get{return Name(Selected());}}
        internal string ActiveName {get{return contact!=null?Name(actor):"None";}}
        internal string ActiveNames
        {
            get{string value="";foreach(ActiveBody body in bodies)value+=(value.Length==0?"":", ")+Name(body.Actor);return value.Length==0?"None":value;}
        }
        internal string CohortLine {get{return cohortStatus;}}
        internal string StatusLine {get{return status;}}
        internal string ShortcutLabel {get{return shortcut==null?"F9":shortcut.Value.ToString();}}
        internal bool BodyDeformation {get{return contact!=null;}set{if(value)EnableSelected();else DisableFocused();}}
        internal bool DiagnosticMode {get{return diagnosticMode.Value;}set{diagnosticMode.Value=value;}}
        internal bool DiagnosticPaused {get{return diagnosticPaused;}set{diagnosticPaused=value;}}
        internal bool DiagnosticFreezePose {get{return diagnosticFreeze.Value;}set{diagnosticFreeze.Value=value;SyncExternalHold();}}
        internal bool DiagnosticShowMesh {get{return diagnosticMesh.Value;}set{diagnosticMesh.Value=value;}}
        internal bool DiagnosticShowPins {get{return diagnosticPins.Value;}set{diagnosticPins.Value=value;}}
        internal bool DiagnosticShowColliders {get{return diagnosticColliders.Value;}set{diagnosticColliders.Value=value;}}
        internal float LiveDamping {get{return C2MaterialProfile.DampingRate;}set{C2MaterialProfile.DampingRate=value;liveDamping.Value=C2MaterialProfile.DampingRate;}}
        internal float LiveElasticity {get{return C2MaterialProfile.Elasticity;}set{C2MaterialProfile.Elasticity=value;liveElasticity.Value=C2MaterialProfile.Elasticity;}}
        internal float LiveGravity {get{return C2MaterialProfile.GravityScale;}set{C2MaterialProfile.GravityScale=value;liveGravity.Value=C2MaterialProfile.GravityScale;}}
        internal float LiveSupport {get{return C2MaterialProfile.SupportStrength;}set{C2MaterialProfile.SupportStrength=value;liveSupport.Value=C2MaterialProfile.SupportStrength;}}
        internal float LiveBulkFreedom {get{return C2FastSoftBackend.BulkFreedom;}set{C2FastSoftBackend.BulkFreedom=Mathf.Clamp(value,0f,.95f);liveBulkFreedom.Value=C2FastSoftBackend.BulkFreedom;}}
        internal float LiveCoreSupport {get{return C2MaterialProfile.CoreSupport;}set{C2MaterialProfile.CoreSupport=value;liveCoreSupport.Value=C2MaterialProfile.CoreSupport;}}
        internal float LiveWiggleFrequency {get{return C2MaterialProfile.WiggleFrequency;}set{C2MaterialProfile.WiggleFrequency=value;liveWiggleFrequency.Value=C2MaterialProfile.WiggleFrequency;}}
        internal float LiveWiggleDamping {get{return C2MaterialProfile.WiggleDamping;}set{C2MaterialProfile.WiggleDamping=value;liveWiggleDamping.Value=C2MaterialProfile.WiggleDamping;}}
        internal float LiveWiggleTravel {get{return C2MaterialProfile.WiggleTravel*1000f;}set{C2MaterialProfile.WiggleTravel=value*.001f;liveWiggleTravel.Value=C2MaterialProfile.WiggleTravel;}}
        internal float LiveWiggleAngle {get{return C2MaterialProfile.WiggleAngle;}set{C2MaterialProfile.WiggleAngle=value;liveWiggleAngle.Value=C2MaterialProfile.WiggleAngle;}}
        internal float LiveDeformationLimit {get{return C2MaterialProfile.DeformationLimit*1000f;}set{C2MaterialProfile.DeformationLimit=value*.001f;liveDeformationLimit.Value=C2MaterialProfile.DeformationLimit;}}
        internal bool GentleSeparation {get{return C2MaterialProfile.SeparationEnabled;}set{C2MaterialProfile.SeparationEnabled=value;gentleSeparation.Value=value;}}
        internal float SeparationGap {get{return C2MaterialProfile.SeparationGap*1000f;}set{C2MaterialProfile.SeparationGap=value*.001f;separationGap.Value=C2MaterialProfile.SeparationGap;}}
        internal float SeparationStrength {get{return C2MaterialProfile.SeparationStrength;}set{C2MaterialProfile.SeparationStrength=value;separationStrength.Value=C2MaterialProfile.SeparationStrength;}}
        internal bool PaintMode
        {
            get{return paintMode;}
            set
            {
                paintMode=value&&IsActive&&SBInputGuard.Ready;
                if(paintMode){DiagnosticMode=true;DiagnosticShowMesh=true;OptionalCompanion("FreeCursor",null);}
                else if(materialBrush!=null)materialBrush.Tick(null,false,false,paintRadius,paintTarget,paintStrength,true);
                SyncExternalHold();
            }
        }
        internal bool PaintElasticity {get{return paintElasticity;}set{paintElasticity=value;paintTarget=value?1f:.5f;}}
        internal float PaintRadius {get{return paintRadius;}set{paintRadius=Mathf.Clamp(value,.005f,.15f);}}
        internal float PaintTarget {get{return paintTarget;}set{paintTarget=Mathf.Clamp(value,paintElasticity?.1f:0f,paintElasticity?2f:1f);}}
        internal float PaintStrength {get{return paintStrength;}set{paintStrength=Mathf.Clamp(value,.1f,8f);}}
        internal string MaterialLine {get{return "Shared material / both actors: "+C2MaterialProfile.Status+(String.IsNullOrEmpty(authoringStatus)?"":"; "+authoringStatus);}}
        internal string PaintLine {get{return (IsActive&&materialBrush!=null?materialBrush.Status:"Enable a character before painting.")+
            (String.IsNullOrEmpty(authoringStatus)?"":" "+authoringStatus)+(String.IsNullOrEmpty(holdNote)?"":" "+holdNote);}}
        internal string DiagnosticLine {get{return (contact==null?"Enable a character to inspect the simulation.":contact.DiagnosticLine)+(String.IsNullOrEmpty(holdNote)?"":" "+holdNote);}}
        internal string SkinSummary {get{return contact==null?"Prepared bank coverage: breasts. Other body regions are not validated.":contact.Summary;}}
        internal void FillPaint(){if(IsActive)C2MaterialProfile.Fill(paintTarget,paintElasticity);}
        internal void SavePaint(){C2MaterialProfile.Save();}
        internal void DiagnosticStep(){if(DiagnosticMode&&diagnosticPaused&&diagnosticStepRequest<int.MaxValue)diagnosticStepRequest++;}
        internal void RestartInspection(){if(IsActive)RebuildCurrent("Scene simulation restarted together.");}
        internal void ReloadBakedMesh()
        {
            PaintMode=false;C2MaterialProfile.Reload();
            if(IsActive)RebuildCurrent("Reloading the shared bank for every active character.");
            authoringStatus="Reloading the baked bank; native animation remains available.";
        }
        internal void OpenMeshWorkshop()
        {
            try
            {
                string folder=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                string assets=Path.Combine(Path.Combine(folder,"native-soft"),C2NativeRuntime.NativeResourceVersion);
                string script=Path.Combine(Path.Combine(assets,"authoring"),"Launch-Editor.ps1");
                if(!File.Exists(script)){authoringStatus="Mesh workshop tools are missing: "+script;return;}
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe","-NoProfile -ExecutionPolicy Bypass -File \""+script+"\"")
                    {UseShellExecute=false,CreateNoWindow=true,WindowStyle=System.Diagnostics.ProcessWindowStyle.Hidden});
                authoringStatus="Opening the mesh workshop in Blender.";
            }
            catch(Exception error){authoringStatus="Editor could not open: "+error.GetBaseException().Message;}
        }
        void Awake()
        {
            Instance=this;
            try
            {
                string folder=Path.Combine(Paths.GameRootPath,"BepInEx/StudioSoftBody-logs");
                Directory.CreateDirectory(folder);
                sessionLog=new StreamWriter(Path.Combine(folder,"latest-session.log"),false);
                sessionLog.AutoFlush=true;Note("Studio Soft Body "+Version+" starting; independent mesh ownership.");
            }
            catch(Exception error){Logger.LogWarning("Session log unavailable: "+error.Message);}
            C2NativeRuntime.PythonPath=Config.Bind("Runtime","Python executable",@"","Python executable containing the installed Newton/Warp runtime.").Value;
            C2NativeRuntime.TraceRequests=Config.Bind("Runtime","Detailed worker trace",false,"Write verbose first-128-request timing traces. Enable only for diagnosis; errors and recovery messages are always retained.").Value;
            C2NativeRuntime.UseFastSolver=Config.Bind("Solver","Fast in-process solver",true,"Simulate inside the game every frame (about one frame of latency). Disable to use the legacy external Python/CUDA worker.").Value;
            C2FastSoftBackend.SubstepHz=Mathf.Clamp(Config.Bind("Solver","Substep rate",480,"Physics substeps per second. Higher is stiffer and more precise, and costs more CPU.").Value,120,960);
            C2FastSoftBackend.Friction=Mathf.Clamp01(Config.Bind("Solver","Contact friction",.35f,"How much skin sticks to hands and bodies that touch it (0 to 1).").Value);
            C2FastSoftBackend.SkinMargin=Mathf.Clamp(Config.Bind("Solver","Contact margin",.0025f,"Gap kept between the skin and touching surfaces, in metres.").Value,0f,.01f);
            C2FastSoftBackend.VolumeStiffness=Mathf.Clamp(Config.Bind("Solver","Volume preservation",1f,"How strongly squeezed tissue keeps its volume.").Value,.05f,5f);
            C2FastSoftBackend.Parallel=Config.Bind("Solver","Solve breasts in parallel",true,"Use a second CPU thread for the right breast.").Value;
            C2FastSoftSolver.OneSided=Config.Bind("Solver","One-sided prop contacts",true,"Studio items push the breast only from outside. An item that is inside the breast (placed there or pushed through) is ignored there, so moving it does not drag the breast from inside. Off: 0.3.5 behaviour.").Value;
            characterCapsules=Config.Bind("Solver","Characters as simple capsules",true,"Other characters (body, hands, penis) touch the breasts as simple capsules along their bones, measured once from their skin. Almost no cost. Off: their full skinned meshes are captured and searched every frame (exact shape, but slow and can make the soft body lag). Applies immediately.");
            C2BoneCapsules.Enabled=characterCapsules.Value;
            characterCapsules.SettingChanged+=delegate{C2BoneCapsules.Enabled=characterCapsules.Value;};
            breastCollision=Config.Bind("Solver","Breasts collide with each other",true,"Where something presses the breasts (hands squeezing, a shaft between them), the left and right breast meet instead of passing into each other. Away from contact their natural shape is left as it is. Applies immediately.");
            C2FastSoftBackend.BreastCollision=breastCollision.Value;
            breastCollision.SettingChanged+=delegate{C2FastSoftBackend.BreastCollision=breastCollision.Value;};
            garmentsFollow=Config.Bind("Solver","Clothes follow the skin",true,"Her own tops, bras and other clothes over the breasts move with the soft skin: a press dents the top, a squeeze squeezes it. Cloth more than 3.5 cm from the skin is left as it is. Off: clothes keep their native shape. Applies immediately.");
            C2SoftMeshContact.GarmentsFollow=garmentsFollow.Value;
            garmentsFollow.SettingChanged+=delegate{C2SoftMeshContact.GarmentsFollow=garmentsFollow.Value;};
            contactOnly=Config.Bind("Solver","Simulate only on contact",true,"Rest mode: the soft body runs only while something touches the breasts (her hands, another character, an item or a surface). Otherwise nothing is captured or simulated and the native breast (and any bone physics plugin) is shown. While touching it only deforms: no extra sag, sway or jiggle from her own movement. Applies immediately.");
            C2FastSoftBackend.ContactOnly=contactOnly.Value;
            contactOnly.SettingChanged+=delegate{C2FastSoftBackend.ContactOnly=contactOnly.Value;};
            propGrip=Config.Bind("Solver","Prop grip under pressure",.25f,new ConfigDescription("How strongly firmly pressed skin sticks to a Studio item (0 to 1). Higher: a hard push carries the breast along instead of slipping into it, but rubbing drags the skin more. Light touches always slide. Applies immediately.",new AcceptableValueRange<float>(0f,1f)));
            C2FastSoftSolver.PropGrip=Mathf.Clamp01(propGrip.Value);
            propGrip.SettingChanged+=delegate{C2FastSoftSolver.PropGrip=Mathf.Clamp01(propGrip.Value);};
            Note(C2NativeRuntime.UseFastSolver?"Fast in-process solver selected.":"Legacy external solver selected.");
            shortcut=Config.Bind("Interface","Panel shortcut",new KeyboardShortcut(KeyCode.F9),"Show or hide the independent Studio Soft Body panel.");
            panelVisible=Config.Bind("Interface","Show panel",false,"Show the Studio Soft Body panel. Enabling a character is always explicit.");
            diagnosticMode=Config.Bind("Inspection","Enabled",true,"Inspect the native solver with pause, step and geometry overlays.");
            diagnosticFreeze=Config.Bind("Inspection","Freeze character pose",false,"Ask an optional Companion to hold its owned pose; native Animator, FK and IK are never disabled.");
            diagnosticMesh=Config.Bind("Inspection","Show simulation mesh",true,"Show solved physics and the native reference mesh.");
            diagnosticPins=Config.Bind("Inspection","Show attachments",true,"Draw attachment vertices.");
            diagnosticColliders=Config.Bind("Inspection","Show contact shapes",true,"Draw admitted collision shapes.");
            liveDamping=Config.Bind("Skin response","Damping rate",4f,"Velocity damping per second.");
            liveElasticity=Config.Bind("Skin response","Elasticity",.35f,"Elastic stiffness multiplier.");
            liveGravity=Config.Bind("Skin response","Gravity scale",1f,"Gravity relative to Earth gravity.");
            liveSupport=Config.Bind("Skin response","Tissue support",.25f,"Internal tissue support multiplier.");
            liveCoreSupport=Config.Bind("Skin response","Internal support",.5f,"Load-bearing internal support from zero to three.");
            liveWiggleFrequency=Config.Bind("Wiggle","Spring return",1.8f,"Inertial support spring frequency in hertz.");
            liveWiggleDamping=Config.Bind("Wiggle","Settling ratio",.55f,"Inertial support spring damping ratio.");
            liveWiggleTravel=Config.Bind("Wiggle","Bone travel",.008f,"Maximum support travel in metres.");
            liveWiggleAngle=Config.Bind("Wiggle","Bone angle",12f,"Maximum support bend in degrees.");
            liveDeformationLimit=Config.Bind("Wiggle","Surface deformation",.03f,"Maximum deformation relative to the native reference in metres.");
            gentleSeparation=Config.Bind("Skin response","Gentle breast separation",true,"Left and right breast do not overlap: where their animated shapes overlap they flatten against each other, and where something presses them together they meet.");
            separationGap=Config.Bind("Skin response","Separation gap",.002f,"Near-contact spacing in metres.");
            separationStrength=Config.Bind("Skin response","Separation strength",.5f,"How much of the left and right breasts' own overlap (in their animated shape) is taken out: 0 = none, 0.5 and above = all of it.");
            skinSoftness=Config.Bind("Skin","Recovery softness",.8f,"Native recovery softness.");
            chestMaxCompression=Config.Bind("Environment","Chest maximum dent",.75f,"Maximum bounded local dent fraction.");
            softTissueStrength=Config.Bind("Skin","Soft tissue strength",.8f,"Soft tissue deformation scale.");
            firmTissueStrength=Config.Bind("Skin","Firm tissue strength",.35f,"Firm tissue deformation scale.");
            softVolume=Config.Bind("Skin","Soft volume",true,"Enable the prepared native soft-volume response.");
            squashSoftness=Config.Bind("Skin","Squash softness",.9f,"Prepared surface response softness.");
            volumeRetention=Config.Bind("Skin","Volume retention",.96f,"Prepared volume response retention.");
            wobbleDamping=Config.Bind("Skin","Wobble damping",.6f,"Prepared secondary motion damping.");
            skinAreas=new ConfigEntry<float>[AreaNames.Length];
            for(int i=0;i<skinAreas.Length;i++)skinAreas[i]=Config.Bind("Skin areas",AreaNames[i],1f,"Legacy regional scale; only prepared-bank regions are supported.");
            liveBulkFreedom=Config.Bind("Skin response","Whole-breast freedom",.92f,"How freely each breast moves as a whole on its attachment: 0 holds every point in place, 0.95 is loose.");
            C2FastSoftBackend.BulkFreedom=Mathf.Clamp(liveBulkFreedom.Value,0f,.95f);
            ConfigEntry<int> responseModel=Config.Bind("Solver","Response model",0,"Soft response the skin settings were tuned for. Older settings move to the current defaults once.");
            if(responseModel.Value<C2MaterialProfile.ResponseModel)
            {
                liveDamping.Value=4f;liveElasticity.Value=.35f;liveSupport.Value=.25f;liveCoreSupport.Value=.5f;
                liveWiggleFrequency.Value=1.8f;liveWiggleDamping.Value=.55f;
                responseModel.Value=C2MaterialProfile.ResponseModel;
                Note("Skin response moved to model "+C2MaterialProfile.ResponseModel+": softer defaults, whole-breast motion.");
            }
            C2MaterialProfile.ConfigureDefaults(liveDamping.Value,liveElasticity.Value);
            C2MaterialProfile.ConfigureWeightDefaults(liveGravity.Value,liveSupport.Value);
            C2MaterialProfile.ConfigureCoreDefault(liveCoreSupport.Value);
            C2MaterialProfile.ConfigureWiggleDefaults(liveWiggleFrequency.Value,liveWiggleDamping.Value,liveWiggleTravel.Value,liveWiggleAngle.Value,liveDeformationLimit.Value);
            C2MaterialProfile.ConfigureSeparationDefaults(gentleSeparation.Value,separationGap.Value,separationStrength.Value);
            panel=SBPanel.Create(this);
            materialBrush=gameObject.AddComponent<C2MaterialBrush>();
            SBInputGuard.Install(delegate{return BlocksPointer;},delegate{return BlocksKeyboard;},Logger);
            if(!SBInputGuard.Ready)status=SBInputGuard.Status;
            Note(SBInputGuard.Status);
        }
        void Update()
        {
            if(closed)return;
            // Raw reading keeps our own configured toggle usable while the panel
            // isolates other BepInEx shortcut queries.
            KeyboardShortcut key=shortcut.Value;
            bool pressed=key.MainKey!=KeyCode.None&&Input.GetKeyDown(key.MainKey);
            if(pressed)foreach(KeyCode modifier in key.Modifiers)if(!Input.GetKey(modifier)){pressed=false;break;}
            if(pressed&&!(panel!=null&&panel.TextEntryActive))Visible=!Visible;
            {long am=C2AllocProfile.Mark();if(panel!=null)panel.Tick();C2AllocProfile.Add(C2AllocProfile.PanelTick,ref am);}
        }
        void LateUpdate()
        {
            if(closed||!IsActive)return;
            for(int i=bodies.Count-1;i>=0;i--)
                if(!CharacterLive(bodies[i].Actor,bodies[i].Root))
                {DisableCharacter(bodies[i].Actor);return;}
            long sceneStarted=System.Diagnostics.Stopwatch.GetTimestamp();
            long am=C2AllocProfile.Mark();C2AllocProfile.Frame();
            try
            {
                float dt=Mathf.Clamp(Time.deltaTime,0f,.1f);
                double time=Time.realtimeSinceStartup;long cohort=++nextCohort;
                C2SharedSceneCapture.BeginFrame(Time.frameCount);
                foreach(ActiveBody body in bodies)
                {
                    C2SharedSceneCapture.MarkOwnedActor(body.Slot,body.ActorId,body.Root);
                    body.World.Tick(dt,body.Root.position);C2AllocProfile.Add(C2AllocProfile.WorldTick,ref am);
                    ConfigureContact(body.Contact,ReferenceEquals(body.Actor,actor));C2AllocProfile.Add(C2AllocProfile.Configure,ref am);
                }
                SyncExternalHold();
                frameContacts.Clear();bool captured=true;
                // Every exact follower write is removed before ANY native pose
                // is captured. No actor can observe a partner's display clone.
                foreach(ActiveBody body in bodies)
                {
                    frameContacts.Add(body.Contact);
                    if(!body.Contact.PrepareGlobalFrame(dt,cohort,time,body.Slot,body.ActorId))captured=false;
                }
                C2AllocProfile.Add(C2AllocProfile.Prepare,ref am);
                foreach(ActiveBody body in bodies)if(!body.Contact.CaptureGlobalNative())captured=false;
                C2AllocProfile.Add(C2AllocProfile.CaptureNative,ref am);
                if(!captured)
                    foreach(ActiveBody body in bodies)body.Contact.HoldGlobalDisplay("Native capture pending; last valid skin and simulation retained");
                bool domainsReady=true;
                foreach(ActiveBody body in bodies)
                    if(!body.Contact.RegisterGlobalCapture(body.Slot,body.ActorId,true))domainsReady=false;
                C2AllocProfile.Add(C2AllocProfile.Register,ref am);
                C2SharedSceneCapture.SealFrame();C2AllocProfile.Add(C2AllocProfile.Seal,ref am);
                foreach(ActiveBody body in bodies)body.Contact.CaptureGlobalContacts();
                C2AllocProfile.Add(C2AllocProfile.CaptureContacts,ref am);
                bool restoredDisplay;long accepted=C2GlobalHostPublication.Publish(frameContacts,out restoredDisplay);
                C2AllocProfile.Add(C2AllocProfile.Publish,ref am);
                if(accepted>0)lastPublishedCohort=accepted;
                bool submit=captured&&domainsReady&&(jointGroup==null||jointGroup.CanSubmit);
                if(submit)
                {
                    if(jointGroup!=null)jointGroup.BeginCohort(cohort,time);
                    foreach(ActiveBody body in bodies)body.Contact.SubmitGlobalFrame();
                    if(jointGroup!=null)jointGroup.EndCohort();
                }
                C2AllocProfile.Add(C2AllocProfile.Submit,ref am);
                bool invalid=false;foreach(ActiveBody body in bodies)if(body.Contact.GlobalDisplayInvalid)invalid=true;
                if(invalid)foreach(ActiveBody body in bodies)body.Contact.HoldGlobalDisplay("Incoming cohort rejected; last valid skin retained");
                cohortStatus=!captured?"Waiting for a complete character pose; skin retained":invalid||restoredDisplay?"Waiting for both results; skin retained":!domainsReady?"Preparing the shared breast model":
                    jointGroup!=null&&jointGroup.HasInFlight?"Solving both characters together; complete frame "+lastPublishedCohort:
                    "Displayed complete frame "+lastPublishedCohort;
                if(jointGroup!=null&&!String.IsNullOrEmpty(jointGroup.LastError))cohortStatus=jointGroup.LastError;
                foreach(ActiveBody body in bodies)body.Contact.FinishGlobalFrame();
                C2AllocProfile.Add(C2AllocProfile.Finish,ref am);
                if(materialBrush!=null)materialBrush.Tick(contact.InspectionFrame,paintMode,paintElasticity,paintRadius,paintTarget,paintStrength,panel!=null&&panel.PointerBlocked);
                if(Time.unscaledTime>=nextLog)
                {
                    nextLog=Time.unscaledTime+10f;
                    foreach(ActiveBody body in bodies)Note(Name(body.Actor)+" | "+body.Contact.Line+" | "+body.World.CoverageNote+" | "+cohortStatus);
                }
            }
            catch(Exception error)
            {
                // A refresh or a failed new upload cannot revoke the user's
                // active-character choice. Transactions already retain/rollback
                // the last valid buffers; retry fresh inputs on the next frame.
                status="Simulation active; retaining last valid skin while retrying: "+error.GetBaseException().Message;
                if(Time.unscaledTime>=nextRecoveryLog)
                {nextRecoveryLog=Time.unscaledTime+2f;Logger.LogError("Studio Soft Body retained after frame error: "+error);Note(status);}
                foreach(ActiveBody body in bodies)
                {
                    try{body.Contact.HoldGlobalDisplay(status);body.Contact.FinishGlobalFrame();}
                    catch(Exception cleanup){if(Time.unscaledTime>=nextRecoveryLog){nextRecoveryLog=Time.unscaledTime+2f;Logger.LogError("Retained frame cleanup: "+cleanup.Message);}}
                }
            }
            finally
            {
                C2AllocProfile.Add(C2AllocProfile.Brush,ref am);
                long elapsed=System.Diagnostics.Stopwatch.GetTimestamp()-sceneStarted;
                sceneHostFrames++;sceneHostTicks+=elapsed;sceneHostPeakTicks=Math.Max(sceneHostPeakTicks,elapsed);
            }
        }
        void ConfigureContact(C2SkinContact target,bool focused)
        {
            target.Enabled=true;target.Softness=Bound(skinSoftness.Value,0f,1f,.8f);
            target.MaxCompression=Bound(chestMaxCompression.Value,.1f,.9f,.75f);
            target.SoftStrength=Bound(softTissueStrength.Value,0f,1f,.8f);target.FirmStrength=Bound(firmTissueStrength.Value,0f,1f,.35f);
            target.SetCageSettings(softVolume.Value,squashSoftness.Value,volumeRetention.Value,wobbleDamping.Value);
            for(int i=0;i<skinAreas.Length;i++)target.SetRegionStrength((C2TissueProfiles.Region)i,Bound(skinAreas[i].Value,0f,2f,1f));
            target.SetDiagnosticOptions(DiagnosticMode,diagnosticPaused,diagnosticStepRequest,focused&&DiagnosticShowMesh,focused&&DiagnosticShowPins,focused&&DiagnosticShowColliders);
        }
        internal void EnableSelected(){EnableCharacter(Selected());}
        internal bool EnableCharacter(OCIChar selected)
        {
            if(closed||!isActiveAndEnabled){status="Studio Soft Body is unavailable.";return false;}
            if(!SBInputGuard.Ready){status=SBInputGuard.Status;Note(status);return false;}
            string legacy=LegacyOwner();
            if(legacy!=null){status=legacy;return false;}
            if(selected==null||selected.charInfo==null||!CharacterLive(selected,selected.charInfo.transform))
            {status="Select a live character in the Studio workspace first.";return false;}
            if(IsCharacterActive(selected)){FocusCharacter(selected);return true;}
            if(bodies.Count>=2){status="Two active characters maximum. Disable a character before adding another.";return false;}
            try
            {
                List<OCIChar> requested=new List<OCIChar>();foreach(ActiveBody body in bodies)requested.Add(body.Actor);requested.Add(selected);
                RebuildBodies(requested,selected);
                status="Enabled "+bodies.Count+"/2: "+ActiveNames+". Focus: "+Name(actor)+". Shared breast bank and material.";
                Note(status);nextLog=0f;
                return true;
            }
            catch(Exception error)
            {
                Logger.LogError("Studio Soft Body enable failed: "+error);
                DisableCharacter("Could not enable: "+error.GetBaseException().Message);return false;
            }
        }
        internal void DisableCharacter(string reason)
        {
            paintMode=false;
            if(materialBrush!=null)materialBrush.Tick(null,false,false,paintRadius,paintTarget,paintStrength,true);
            ReleaseExternalHold();
            contact=null;world=null;actor=null;actorRoot=null;diagnosticPaused=false;diagnosticStepRequest=0;holdNote="";
            DisposeBodies();
            status=reason;
            Note(reason);
        }
        internal bool IsCharacterActive(OCIChar value)
        {foreach(ActiveBody body in bodies)if(ReferenceEquals(body.Actor,value))return true;return false;}
        internal bool FocusCharacter(OCIChar value)
        {
            foreach(ActiveBody body in bodies)
                if(ReferenceEquals(body.Actor,value))
                {
                    if(!ReferenceEquals(actor,value))
                    {
                        PaintMode=false;ReleaseExternalHold();actor=body.Actor;actorRoot=body.Root;world=body.World;contact=body.Contact;
                    }
                    status="Focus: "+Name(actor)+". Shared material affects "+bodies.Count+" active character(s).";return true;
                }
            status="Enable the selected character before focusing its skin controls.";return false;
        }
        internal void FocusSelected(){FocusCharacter(Selected());}
        internal void DisableFocused(){if(actor!=null)DisableCharacter(actor);}
        internal bool DisableCharacter(OCIChar value)
        {
            if(!IsCharacterActive(value))return false;
            List<OCIChar> requested=new List<OCIChar>();
            foreach(ActiveBody body in bodies)if(!ReferenceEquals(body.Actor,value)&&CharacterLive(body.Actor,body.Root))requested.Add(body.Actor);
            OCIChar focus=requested.Count==0?null:ReferenceEquals(actor,value)?requested[0]:actor;
            try
            {
                RebuildBodies(requested,focus);
                status="Disabled "+Name(value)+"; original mesh restored. Active "+bodies.Count+"/2.";Note(status);return true;
            }
            catch(Exception error){Logger.LogError("Membership rebuild: "+error);DisableCharacter("Stopped safely after membership change: "+error.GetBaseException().Message);return false;}
        }
        void RebuildCurrent(string reason)
        {
            List<OCIChar> requested=new List<OCIChar>();foreach(ActiveBody body in bodies)requested.Add(body.Actor);
            try{RebuildBodies(requested,actor);status=reason;}
            catch(Exception error){Logger.LogError("Simulation rebuild: "+error);DisableCharacter("Stopped safely: "+error.GetBaseException().Message);}
        }
        void RebuildBodies(List<OCIChar> requested,OCIChar focus)
        {
            PaintMode=false;ReleaseExternalHold();contact=null;world=null;actor=null;actorRoot=null;
            DisposeBodies();lastPublishedCohort=0;cohortStatus="Preparing both characters together";
            if(requested.Count>2)throw new InvalidOperationException("Two active characters maximum");
            string[] keys=new string[requested.Count];
            for(int i=0;i<requested.Count;i++)keys[i]=CharacterId(requested[i])+":"+requested[i].charInfo.GetInstanceID();
            if(requested.Count>1&&!C2NativeRuntime.UseFastSolver)jointGroup=new C2JointNativeGroup(keys);
            for(int i=0;i<requested.Count;i++)
            {
                OCIChar value=requested[i];Transform root=value.charInfo.transform;
                if(!CharacterLive(value,root))throw new InvalidOperationException("Character was removed during membership change");
                ActiveBody body=new ActiveBody {Actor=value,Root=root,ActorId=CharacterId(value),Slot=i};bodies.Add(body);
                body.World=new C2Environment(value);
                Transform guide=value.guideObject==null?root:value.guideObject.transformTarget;
                body.Contact=new C2SkinContact(value,root,guide,null,0f);
                body.Contact.SetBackendFactory(jointGroup==null?C2NativeRuntime.CreateFactory():jointGroup.FactoryFor(i));
                body.Contact.SetEnvironment(body.World);ConfigureContact(body.Contact,ReferenceEquals(value,focus));
            }
            if(bodies.Count>0)FocusCharacter(focus??bodies[0].Actor);
        }
        void DisposeBodies()
        {
            // Followers and private mesh leases must be released before worlds.
            foreach(ActiveBody body in bodies)try{if(body.Contact!=null)body.Contact.Dispose();}catch(Exception error){Logger.LogError("Mesh restoration: "+error);}
            foreach(ActiveBody body in bodies)try{if(body.World!=null)body.World.Dispose();}catch(Exception error){Logger.LogError("Contact cleanup: "+error);}
            bodies.Clear();frameContacts.Clear();
            if(jointGroup!=null){jointGroup.Dispose();jointGroup=null;}
            C2SharedSceneCapture.Disable();
        }
        static int CharacterId(OCIChar value)
        {
            if(Studio.Studio.IsInstance()&&Studio.Studio.Instance.dicObjectCtrl!=null)
                foreach(var row in Studio.Studio.Instance.dicObjectCtrl)if(ReferenceEquals(row.Value,value))return row.Key;
            return -1;
        }
        static bool CharacterLive(OCIChar value,Transform expectedRoot)
        {
            if(value==null||value.charInfo==null||expectedRoot==null||value.charInfo.transform!=expectedRoot||!Studio.Studio.IsInstance())return false;
            var objects=Studio.Studio.Instance.dicObjectCtrl;
            if(objects==null)return false;
            foreach(var row in objects)if(ReferenceEquals(row.Value,value))return true;
            return false;
        }
        internal static OCIChar Selected()
        {try{foreach(OCIChar value in StudioAPI.GetSelectedCharacters())return value;}catch{}return null;}
        internal static string Name(OCIChar value)
        {try{return value!=null&&value.charInfo!=null?value.charInfo.chaFile.parameter.fullname:"None";}catch{return "Unknown character";}}
        static string LegacyOwner()
        {
            try
            {
                PluginInfo info;
                if(Chainloader.PluginInfos.TryGetValue("org.codex.koikatsu.companion2",out info)&&info.Metadata.Version.CompareTo(new System.Version(0,6,0))<0)
                    return "Companion "+info.Metadata.Version+" still owns deformation. Install Companion 0.6.0+ and restart Studio before enabling Soft Body.";
                foreach(Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    Type type=assembly.GetType("Companion2.C2Plugin",false);if(type==null)continue;
                    FieldInfo field=type.GetField("Version",BindingFlags.Public|BindingFlags.Static);
                    string text=field==null?null:field.GetRawConstantValue() as string;
                    if(text==null||new System.Version(text).CompareTo(new System.Version(0,6,0))<0)
                        return "An older Companion deformation owner is loaded. Install Companion 0.6.0+ and restart Studio.";
                }
            }
            catch(Exception error){return "Cannot verify exclusive mesh ownership: "+error.GetBaseException().Message;}
            return null;
        }
        static Type companionApi;
        static MethodInfo companionControlled,companionCursor,companionHold;
        static float nextCompanionLookup;
        static bool FindCompanion()
        {
            if(companionApi!=null)return true;
            if(Time.unscaledTime<nextCompanionLookup)return false;
            nextCompanionLookup=Time.unscaledTime+1f;
            foreach(Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type=assembly.GetType("Companion2.Companion2Api",false);if(type==null)continue;
                companionControlled=type.GetMethod("ControlledCharacter",BindingFlags.Public|BindingFlags.Static);
                companionCursor=type.GetMethod("FreeCursor",BindingFlags.Public|BindingFlags.Static);
                companionHold=type.GetMethod("SetExternalPoseHold",BindingFlags.Public|BindingFlags.Static);
                companionApi=type;return true;
            }
            return false;
        }
        static bool CompanionOwns(OCIChar value)
        {
            try
            {
                return value!=null&&FindCompanion()&&companionControlled!=null&&ReferenceEquals(companionControlled.Invoke(null,null),value);
            }
            catch{return false;}
        }
        static bool OptionalCompanion(string name,object[] arguments)
        {
            try
            {
                if(!FindCompanion())return false;
                MethodInfo method=name=="FreeCursor"?companionCursor:companionHold;if(method==null)return false;
                object result=method.Invoke(null,arguments);
                return method.ReturnType!=typeof(bool)||(bool)result;
            }
            catch{return false;}
        }
        void SyncExternalHold()
        {
            bool wanted=IsActive&&(paintMode||DiagnosticMode&&DiagnosticFreezePose);
            bool owned=wanted&&CompanionOwns(actor);
            if(externalHold&&!owned)ReleaseExternalHold();
            if(owned&&!externalHold){externalHold=OptionalCompanion("SetExternalPoseHold",new object[]{true});if(externalHold)externalHoldActor=actor;}
            holdNote=wanted?(externalHold?"Companion pose held.":"Pose hold requires Companion control; native animation / FK / IK continue."):"";
        }
        void ReleaseExternalHold()
        {
            if(externalHold&&CompanionOwns(externalHoldActor))OptionalCompanion("SetExternalPoseHold",new object[]{false});
            externalHold=false;externalHoldActor=null;
        }
        internal string StatusJson()
        {
            string members="";
            foreach(ActiveBody body in bodies)
                members+=(members.Length==0?"":",")+"{\"id\":"+body.ActorId+",\"slot\":"+body.Slot+",\"name\":\""+Escape(Name(body.Actor))+
                    "\",\"focused\":"+ReferenceEquals(body.Actor,actor).ToString().ToLowerInvariant()+",\"physics\":\""+Escape(body.Contact.Line)+"\"}";
            return "{\"available\":true,\"version\":\""+Version+"\",\"active\":"+IsActive.ToString().ToLowerInvariant()+
                ",\"activeCharacter\":\""+Escape(ActiveName)+"\",\"maxActiveCharacters\":2,\"activeCount\":"+bodies.Count+",\"characters\":["+members+"],\"panelVisible\":"+Visible.ToString().ToLowerInvariant()+
                ",\"status\":\""+Escape(status)+"\",\"cohort\":\""+Escape(cohortStatus)+"\",\"lastPublishedCohort\":"+lastPublishedCohort+
                ",\"sharedMaterial\":true,\"physics\":\""+Escape(contact==null?"Inactive":contact.Line)+"\"}";
        }
        internal string PerformanceJson()
        {
            string members="";
            foreach(ActiveBody body in bodies)
                members+=(members.Length==0?"":",")+"{\"id\":"+body.ActorId+",\"name\":\""+Escape(Name(body.Actor))+"\",\"host\":"+body.Contact.PerformanceJson()+
                    ",\"environment\":\""+Escape(body.World.PerformanceNote)+"\"}";
            return "{\"version\":\""+Version+"\",\"active\":"+IsActive.ToString().ToLowerInvariant()+
                ",\"host\":"+(contact==null?"null":contact.PerformanceJson())+
                ",\"environment\":\""+Escape(world==null?"Inactive":world.PerformanceNote)+"\",\"characters\":["+members+"],\"lastPublishedCohort\":"+lastPublishedCohort+
                ",\"sharedCapture\":"+C2SharedSceneCapture.PerformanceJson()+",\"allocations\":"+C2AllocProfile.Json()+
                ",\"sceneHost\":{\"frames\":"+sceneHostFrames+",\"totalMilliseconds\":"+HostMilliseconds(sceneHostTicks)+
                ",\"meanMilliseconds\":"+HostMilliseconds(sceneHostFrames==0?0:sceneHostTicks/sceneHostFrames)+",\"peakMilliseconds\":"+HostMilliseconds(sceneHostPeakTicks)+"}}";
        }
        static string HostMilliseconds(long ticks)
        {return (ticks*1000.0/System.Diagnostics.Stopwatch.Frequency).ToString("R",System.Globalization.CultureInfo.InvariantCulture);}
        void Note(string message)
        {try{if(sessionLog!=null)sessionLog.WriteLine(DateTime.UtcNow.ToString("o")+" "+message);}catch{}}
        static string Escape(string value){return (value??"").Replace("\\","\\\\").Replace("\"","\\\"").Replace("\r"," ").Replace("\n"," ");}
        static float Bound(float value,float minimum,float maximum,float fallback)
        {return Single.IsNaN(value)||Single.IsInfinity(value)?fallback:Mathf.Clamp(value,minimum,maximum);}
        void OnDisable(){if(panel!=null)panel.SetOwnerEnabled(false);if(!closed)DisableCharacter("Studio Soft Body disabled; original meshes restored.");}
        void OnEnable(){if(panel!=null)panel.SetOwnerEnabled(true);}
        void OnApplicationFocus(bool focused){if(!focused)PaintMode=false;}
        void OnDestroy()
        {
            if(closed)return;closed=true;DisableCharacter("Studio Soft Body closed.");SBInputGuard.Dispose();
            if(panel!=null){panel.Dispose();panel=null;}if(Instance==this)Instance=null;
            C2MaterialProfile.Save();
            try{if(sessionLog!=null)sessionLog.Dispose();}catch{}sessionLog=null;
        }
    }

    public static class SoftBodyApi
    {
        public static bool EnableCharacter(OCIChar actor){return SBPlugin.Instance!=null&&SBPlugin.Instance.EnableCharacter(actor);}
        public static bool DisableCharacter(OCIChar actor){return SBPlugin.Instance!=null&&SBPlugin.Instance.DisableCharacter(actor);}
        public static bool FocusCharacter(OCIChar actor){return SBPlugin.Instance!=null&&SBPlugin.Instance.FocusCharacter(actor);}
        public static void OpenPanel(){if(SBPlugin.Instance!=null)SBPlugin.Instance.Visible=true;}
        public static string Status(){return SBPlugin.Instance==null?"{\"available\":false}":SBPlugin.Instance.StatusJson();}
        public static string Performance(){return SBPlugin.Instance==null?"{\"available\":false}":SBPlugin.Instance.PerformanceJson();}
        public static bool IsActive(OCIChar actor){return actor!=null&&SBPlugin.Instance!=null&&SBPlugin.Instance.IsCharacterActive(actor);}
        public static bool BlocksPointer(){return SBPlugin.Instance!=null&&SBPlugin.Instance.BlocksPointer;}
        public static bool BlocksKeyboard(){return SBPlugin.Instance!=null&&SBPlugin.Instance.BlocksKeyboard;}
    }
}

