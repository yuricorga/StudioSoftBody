using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using KKAPI.Studio;
using KKAPI.Studio.SaveLoad;
using Studio;
using UnityEngine;

namespace StudioSoftBody
{
    [BepInPlugin(Guid,SBBuild.Name,Version)]
    [BepInProcess("CharaStudio")]
    [BepInDependency("marco.kkapi")]
    [BepInDependency("com.bepis.bepinex.extendedsave")]
    // After every plugin that still poses a character late in the frame (Studio Companion 20000, Animation Creator 25000,
    // Companion's dance heels 30000): the skin and the skirt must see the pose that is drawn.
    [DefaultExecutionOrder(30500)]
    public sealed class SBPlugin : BaseUnityPlugin
    {
        public const string Guid=SBBuild.Guid,Version="0.4.13";
        internal static SBPlugin Instance;
        // Main thread only.
        internal static void LogInfo(string message){SBPlugin p=Instance;if(p!=null){p.Logger.LogInfo(message);p.Note(message);}}
        internal static void LogWarning(string message){SBPlugin p=Instance;if(p!=null){p.Logger.LogWarning(message);p.Note(message);}}
        ConfigEntry<KeyboardShortcut> shortcut,paintUndo,paintRedo;
        ConfigEntry<KeyCode> paintSize,paintStrength,paintSwap;
        ConfigEntry<bool> diagnosticMode,diagnosticMesh,diagnosticPins,diagnosticColliders,diagnosticHide,jellyLayer;
        ConfigEntry<bool> softVolume;
        // Global settings are config entries; a character's own ones are kept here and in the scene.
        internal readonly SBStore Store=new SBStore();
        readonly Action<float>[] setGlobal=new Action<float>[(int)SB.Count];
        // Read by the panel, which shows them as plain options.
        internal ConfigEntry<bool> characterCapsules,mouthContact;
        internal ConfigEntry<bool> panelDescriptions;
        internal ConfigEntry<float> panelOpacity; internal ConfigEntry<string> tutorialSeen;
        // Not saved: every Studio session starts with the panel closed.
        bool panelVisible;
        SBPanel panel;
        C2SkinContact contact;
        C2MaterialBrush materialBrush;
        OCIChar actor;
        sealed class ActiveBody
        {
            internal OCIChar Actor;
            internal Transform Root;
            internal int ActorId,Slot,Detail; internal bool Lower;
            internal C2Environment World;
            internal C2SkinContact Contact;
            internal C2BustColliderFilter BustColliders;
        }
        readonly List<ActiveBody> bodies=new List<ActiveBody>(2);
        readonly List<Transform> heldRoots=new List<Transform>(2);
        readonly List<C2SkinContact> frameContacts=new List<C2SkinContact>(2);
        long nextCohort,lastPublishedCohort;
#if TESTVER
        long sceneHostTicks; // of the whole LateUpdate, for the live measuring scripts
#endif
        string cohortStatus="No active simulation";
        bool diagnosticPaused,paintMode,closed;
        int diagnosticStepRequest;
        string status="Select a character in the Studio workspace, then enable it.",authoringStatus="";
        StreamWriter sessionLog;
        float nextLog,nextRecoveryLog;
        internal bool BlocksPointer {get{return isActiveAndEnabled&&(PaintMode||panel!=null&&panel.PointerBlocked);}}
        // While painting, the camera keeps every button but a press on the breast, and the wheel without Ctrl or Shift.
        bool BlocksCamera {get{return isActiveAndEnabled&&(PaintMode&&materialBrush!=null&&materialBrush.Holds||panel!=null&&panel.PointerBlocked);}}
        bool BlocksWheel {get{return isActiveAndEnabled&&(PaintMode&&C2MaterialBrush.WheelKeys||panel!=null&&panel.PointerBlocked);}}
        internal bool BlocksKeyboard {get{return isActiveAndEnabled&&(PaintMode||panel!=null&&panel.KeyboardBlocked);}}
        internal bool IsActive {get{return bodies.Count>0;}}
        internal OCIChar ActiveCharacter {get{return actor;}}
        internal bool Visible
        {
            get{return panelVisible;}
            set
            {
                if(!value&&panelVisible&&panel!=null)panel.BlockClosingFrame();
                panelVisible=value;
                if(!value)PaintMode=false;
            }
        }
        internal string ActiveName {get{return contact!=null?Name(actor):"None";}}
        internal string ActiveNames
        {
            get{string value="";foreach(ActiveBody body in bodies)value+=(value.Length==0?"":", ")+Name(body.Actor);return value.Length==0?"None":value;}
        }
        internal string CohortLine {get{return cohortStatus;}}
        internal string StatusLine {get{return status;}}
        internal string ShortcutLabel {get{return shortcut==null?"F9":shortcut.Value.ToString();}}
        internal bool BodyDeformation {get{return contact!=null;}}
        internal bool DiagnosticMode {get{return diagnosticMode.Value;}set{diagnosticMode.Value=value;}}
        internal bool DiagnosticPaused {get{return diagnosticPaused;}set{diagnosticPaused=value;}}
        internal bool DiagnosticShowMesh {get{return diagnosticMesh.Value;}set{diagnosticMesh.Value=value;}}
        internal bool DiagnosticShowPins {get{return diagnosticPins.Value;}set{diagnosticPins.Value=value;}}
        internal bool DiagnosticShowColliders {get{return diagnosticColliders.Value;}set{diagnosticColliders.Value=value;}}
        internal bool DiagnosticHideBehind {get{return diagnosticHide.Value;}set{diagnosticHide.Value=value;}}
        internal bool JellyLayer {get{return jellyLayer.Value;}set{jellyLayer.Value=value;}}
        // actor null: the global setting.
        internal float Get(OCIChar of,SB setting){return Store.Get(of,setting);}
        internal void Set(OCIChar of,SB setting,float value)
        {
            if(of!=null){Store.Edit(of).Set(setting,value);return;}
            setGlobal[(int)setting](SBField.All[(int)setting].Clamp(value));
        }
        void Global(SB setting,ConfigEntry<float> entry)
        {
            setGlobal[(int)setting]=delegate(float v){entry.Value=v;};Action apply=delegate{Store.SetGlobal(setting,entry.Value);Mirror();};
            Store.SetGlobal(setting,entry.Value);entry.SettingChanged+=delegate{apply();};
        }
        void Global(SB setting,ConfigEntry<bool> entry)
        {
            setGlobal[(int)setting]=delegate(float v){entry.Value=v>.5f;};
            Store.SetGlobal(setting,entry.Value?1f:0f);entry.SettingChanged+=delegate{Store.SetGlobal(setting,entry.Value?1f:0f);Mirror();};
        }
        void Global(SB setting,ConfigEntry<int> entry)
        {
            setGlobal[(int)setting]=delegate(float v){entry.Value=Mathf.RoundToInt(v);};
            Store.SetGlobal(setting,entry.Value);entry.SettingChanged+=delegate{Store.SetGlobal(setting,entry.Value);};
        }
        static readonly string[] PartNames={"Soft","Firmness","Shape hold","Jiggle","Jiggle speed","Jiggle settling","Jiggle ripple","Jiggle from touch","Dent spread"};
        void PartConfig(string section,SB first)
        {
            Global(first,Config.Bind(section,PartNames[0],false,"Soft and jiggling. Its own simulation beside the breasts. Each character can override it in the panel."));
            for(int i=1;i<PartNames.Length;i++)
            {
                SBField f=SBField.All[(int)first+i];
                Global((SB)((int)first+i),Config.Bind(section,PartNames[i],f.Default,new ConfigDescription("See the panel. Each character can override it there. Applies immediately.",new AcceptableValueRange<float>(f.Min,f.Max))));
            }
        }
        // The shared paint file also carries the global sliders, for older versions of the plugin.
        void Mirror()
        {
            C2MaterialProfile.DampingRate=Store.Global(SB.Damping);C2MaterialProfile.Elasticity=Store.Global(SB.Elasticity);
            C2MaterialProfile.GravityScale=Store.Global(SB.Gravity);C2MaterialProfile.SupportStrength=Store.Global(SB.Support);C2MaterialProfile.CoreSupport=Store.Global(SB.Core);
            C2MaterialProfile.WiggleFrequency=Store.Global(SB.Frequency);C2MaterialProfile.WiggleDamping=Store.Global(SB.Settling);C2MaterialProfile.DeformationLimit=Store.Global(SB.Limit);
            C2MaterialProfile.SeparationEnabled=Store.Global(SB.Separation)>.5f;C2MaterialProfile.SeparationGap=Store.Global(SB.SeparationGap);C2MaterialProfile.SeparationStrength=Store.Global(SB.SeparationStrength);
        }
        internal bool PaintMode
        {
            get{return paintMode;}
            set
            {
                paintMode=value&&IsActive&&SBInputGuard.Ready;
                if(!paintMode&&materialBrush!=null)materialBrush.Tick(null,false,true,true,null);
            }
        }
        internal C2MaterialBrush Brush {get{return materialBrush;}}
        internal string MaterialLine {get{return C2MaterialProfile.Status+(String.IsNullOrEmpty(authoringStatus)?"":"; "+authoringStatus);}}
        internal string DiagnosticLine {get{return (contact==null?"Enable a character to inspect the simulation.":contact.DiagnosticLine);}}
        internal string SkinSummary {get{return contact==null?"Prepared bank coverage: breasts. Other body regions are not validated.":contact.Summary;}}
        // The character the brush paints for (its own map), or null for the shared map.
        internal OCIChar PaintFor;
        internal void SavePaint(){C2MaterialProfile.Save();}
        internal void DiagnosticStep(){if(DiagnosticMode&&diagnosticPaused&&diagnosticStepRequest<int.MaxValue)diagnosticStepRequest++;}
        internal void RestartInspection(){if(IsActive)RebuildCurrent("Scene simulation restarted together.");}
        internal void ReloadBakedMesh()
        {
            PaintMode=false;C2MaterialProfile.Reload();
            if(IsActive)RebuildCurrent("Reloading the shared bank for every active character.");
            authoringStatus="Reloading the baked bank; native animation remains available.";
        }
        void Awake()
        {
            Instance=this;gameObject.AddComponent<SBCapsuleGizmo>();
            try
            {
                string folder=Path.Combine(Paths.GameRootPath,SBBuild.Logs);
                Directory.CreateDirectory(folder);
                sessionLog=new StreamWriter(Path.Combine(folder,"latest-session.log"),false);
                sessionLog.AutoFlush=true;Note("Studio Soft Body "+Version+" starting; independent mesh ownership.");
            }
            catch(Exception error){Logger.LogWarning("Session log unavailable: "+error.Message);}
            C2Vectors.Start();Note("Vector instructions "+(C2Vectors.On?"on.":"off: everything is worked out one by one (more CPU)."));
            C2FastSoftBackend.SubstepHz=Mathf.Clamp(Config.Bind("Solver","Substep rate",480,"Physics substeps per second. Higher is stiffer and more precise, and costs more CPU.").Value,120,960);
            // Breast to breast: how fast the two skins push apart and let go (share per frame).
            C2FastSoftSolver.PeerRelax=Mathf.Clamp(Config.Bind("Solver","Breast contact push speed",.25f,"Share of the overlap between two characters' breasts pushed out each frame at 45 FPS, by each side (0.05 to 0.45; faster frames take a smaller share, so the speed stays the same). Higher presses in faster; 0.4 already makes the breasts bounce.").Value,.05f,.45f);
            C2FastSoftSolver.PeerRelease=Mathf.Clamp(Config.Bind("Solver","Breast contact release speed",.4f,"Share of the push given back each frame at 45 FPS once the breasts move apart (0.05 to 1). Higher lets go faster.").Value,.05f,1f);
            C2FastSoftBackend.Friction=Mathf.Clamp01(Config.Bind("Solver","Contact friction",.35f,"How much skin sticks to hands and bodies that touch it (0 to 1).").Value);
            C2FastSoftBackend.SkinMargin=Mathf.Clamp(Config.Bind("Solver","Contact margin",.0025f,"Gap kept between the skin and touching surfaces, in metres.").Value,0f,.01f);
            C2FastSoftBackend.VolumeStiffness=Mathf.Clamp(Config.Bind("Solver","Volume preservation",1f,"How strongly squeezed tissue keeps its volume.").Value,.05f,5f);
            C2FastSoftBackend.Parallel=Config.Bind("Solver","Solve breasts in parallel",true,"Use a second CPU thread for the right breast.").Value;
            C2FastSoftSolver.OneSided=Config.Bind("Solver","One-sided prop contacts",true,"Studio items push the breast only from outside. An item that is inside the breast (placed there or pushed through) is ignored there, so moving it does not drag the breast from inside. Off: 0.3.5 behaviour.").Value;
            characterCapsules=Config.Bind("Solver","Characters as simple capsules",true,"Other characters (body, hands, penis) touch the breasts as simple capsules along their bones, measured once from their skin. Almost no cost. Off: their full skinned meshes are captured and searched every frame (exact shape, but slow and can make the soft body lag). Applies immediately.");
            C2BoneCapsules.Enabled=characterCapsules.Value;
            characterCapsules.SettingChanged+=delegate{C2BoneCapsules.Enabled=characterCapsules.Value;};
            mouthContact=Config.Bind("Solver","Mouths",true,"Another character's face, lips and open mouth touch the breasts with their real shape, following every expression (teeth and tongue do not touch): a nipple can go between the lips and into an open mouth. Off: the whole head is one round shape. Applies immediately.");
            C2BoneCapsules.MouthContact=mouthContact.Value;
            mouthContact.SettingChanged+=delegate{C2BoneCapsules.MouthContact=mouthContact.Value;};
            Global(SB.SuctionOn,Config.Bind("Solver","Mouth suction on",true,"A mouth on the breast gently draws the skin in front of the lips into it (sucking). Off: the mouth only touches. Applies immediately."));
            Global(SB.Suction,Config.Bind("Solver","Mouth suction strength",.5f,new ConfigDescription("How strongly the mouth draws the skin in, when mouth suction is on. Applies immediately.",new AcceptableValueRange<float>(0f,1f))));
            Global(SB.OwnArms,Config.Bind("Solver","Her own arms touch her breasts",true,"The character's forearms and upper arms (below the shoulder) press the breasts like the hands do: arms squeezing them together, a forearm resting across or under them. Off: only hands and fingers touch them. Applies immediately."));
            Global(SB.Garments,Config.Bind("Solver","Clothes follow the skin",true,"Clothes over the breasts, and over the butt and thighs while they are soft, move with the skin and stay over it. So do accessories worn on the chest. Gloves and sleeves do not. Cloth more than 3.5 cm from the skin is left as it is. Off: clothes keep their native shape. Applies immediately."));
            Global(SB.Skirts,Config.Bind("Solver","Skirts lie on her",false,"Skirts hang like cloth, lie on her hips and legs as they are drawn, and hands, arms, bodies, items, the ground and furniture hold them off; a jacket's hem over one and a petticoat under it go along. Off: the game's own skirt, which floats around her and lets the thighs through. Needs Clothes follow the skin. A skirt posed by hand (FK) is left alone. Applies immediately."));
            Global(SB.Breasts,Config.Bind("Breasts","Soft",true,"The breasts are soft: hands, bodies and items press into them. Off: they keep the shape and movement the game and other plugins give them, and cost almost nothing; butt, thighs and skirts can still be on. Each character can override it in the panel. Applies immediately."));
            Global(SB.ContactOnly,Config.Bind("Solver","Simulate only on contact",true,"Rest mode: the soft body runs only while something touches the breasts (her hands, another character, an item or a surface). Otherwise they are not simulated and the native breast (and any bone physics plugin) is shown. While touching it only deforms: no extra sag, sway or jiggle from her own movement. Applies immediately."));
            Global(SB.PropGrip,Config.Bind("Solver","Prop grip under pressure",.1f,new ConfigDescription("How strongly firmly pressed skin sticks to a Studio item (0 to 1). Higher: a hard push carries the breast along instead of slipping into it, but rubbing drags the skin more. Light touches always slide. Applies immediately.",new AcceptableValueRange<float>(0f,1f))));
            Global(SB.HandsReach,Config.Bind("Solver","Hands reach the breasts",true,"Takes hand and arm colliders (for example from KK_Colliders) off the breast bones of enabled characters, so hands are not pushed away before they touch the skin. The soft body handles hands like any other contact. Restored when the character is disabled. Applies immediately."));
            Global(SB.SkinDetail,Config.Bind("Solver","Breast skin split",0,new ConfigDescription("Subdivides the breast skin of enabled characters, once, so fingers leave their own shape instead of a few flat facets. 0: the body's own mesh. 2: each breast triangle split in two. 4: split in four (sharpest, costs the most). The look at rest and clothes are unchanged. Applies immediately (the soft body restarts).",new AcceptableValueList<int>(0,2,4))));
            PartConfig("Butt",SB.Butt);PartConfig("Thighs",SB.Thighs);
            Global(SB.ThighsReach,Config.Bind("Thighs","Jiggle reach",SBField.All[(int)SB.ThighsReach].Default,new ConfigDescription("How far down the thighs the jiggle and its ripple go. 0: only the upper thigh. 1: almost down to the knee. Each character can override it in the panel. Applies immediately.",new AcceptableValueRange<float>(0f,1f))));
            Global(SB.SmallVolume,Config.Bind("Solver","Small breast volume",true,"Characters with small breasts (under about 1.1 litres each) are simulated with a lighter volume made for that size. It keeps its shape better, folds less when bouncing and takes about half the solver time. Their base feel is also firmer to match; the sliders still work on top. Large breasts are not affected. Applies immediately."));
            Global(SB.SmoothDents,Config.Bind("Solver","Smooth dents",true,"Evens out the skin around a pressing hand, so it wraps each finger in a rounded dent instead of spikes and sharp facets, and keeps a pressed or lifted breast from folding into sharp ridges. Applies immediately."));
            shortcut=Config.Bind("Interface","Panel shortcut",new KeyboardShortcut(KeyCode.F9),"Show or hide the independent Studio Soft Body panel.");
            paintSize=Config.Bind("Paint keys","Brush size key",KeyCode.LeftControl,"Hold it and turn the mouse wheel to change the brush size while painting. A left key also accepts its right twin (Left Control: either Ctrl).");
            paintStrength=Config.Bind("Paint keys","Brush strength key",KeyCode.LeftShift,"Hold it and turn the mouse wheel to change the brush strength while painting. A left key also accepts its right twin.");
            paintSwap=Config.Bind("Paint keys","Swap Softer and Firmer key",KeyCode.LeftAlt,"Hold it while painting to use Firmer instead of Softer and the other way round. A left key also accepts its right twin.");
            paintUndo=Config.Bind("Paint keys","Undo",new KeyboardShortcut(KeyCode.Z,KeyCode.LeftControl),"Undoes the last paint stroke while Paint is on.");
            paintRedo=Config.Bind("Paint keys","Redo",new KeyboardShortcut(KeyCode.Y,KeyCode.LeftControl),"Redoes the last undone paint stroke while Paint is on.");
            panelOpacity=Config.Bind("Interface","Panel opacity",1f,new ConfigDescription("How solid the panel's background is: 1 is solid, lower lets the scene show through. Text stays readable.",new AcceptableValueRange<float>(.2f,1f)));
            panelDescriptions=Config.Bind("Interface","Show descriptions",false,"Print each setting's help under it in the panel. Off: hover a setting's name to read it.");
            tutorialSeen=Config.Bind("Interface","Tutorial seen",SBBuild.Test?SBPanel.TourOf:"","The version whose tutorial was already shown. Empty it to see the tutorial at the next start; Show tutorial on the panel's Tools tab shows it at any time.");
            diagnosticMode=Config.Bind("Inspection","Enabled",true,"Pause and step the soft body, and draw what it works with (Tools tab).");
            diagnosticMesh=Config.Bind("Inspection","Show simulation mesh",false,"Draw what is simulated: breasts, butt, thighs and skirt.");
            diagnosticPins=Config.Bind("Inspection","Show attachments",false,"Draw the points that hold it to the body.");
            diagnosticColliders=Config.Bind("Inspection","Show contact shapes",false,"Draw everything it can touch: hands, bodies, items and rooms.");
            diagnosticHide=Config.Bind("Inspection","Hide what is behind",false,"Inspection lines behind the body, a hand or an item are not drawn, like the far side of a breast. Off: they show through everything.");
            C2DeformationOverlay.HideBehind=diagnosticHide.Value;diagnosticHide.SettingChanged+=(s,e)=>C2DeformationOverlay.HideBehind=diagnosticHide.Value;
            jellyLayer=Config.Bind("Compatibility","IsvratEverythingJellyPhysic jiggle under the soft body",true,"With IsvratEverythingJellyPhysic installed: it keeps jiggling a character while the soft body is on for her, and the soft body's deformation goes on top. Its breast physics turns off for her meanwhile (the saved setting is not changed). Off: it pauses on her completely until the soft body lets her go.");
            C2JellyCompat.Layer=jellyLayer.Value;jellyLayer.SettingChanged+=(s,e)=>C2JellyCompat.Layer=jellyLayer.Value;
            Global(SB.Damping,Config.Bind("Skin response","Damping rate",4f,"Velocity damping per second."));
            Global(SB.Elasticity,Config.Bind("Skin response","Elasticity",.35f,"Elastic stiffness multiplier."));
            Global(SB.Gravity,Config.Bind("Skin response","Gravity scale",.67f,"Gravity relative to Earth gravity."));
            Global(SB.Support,Config.Bind("Skin response","Tissue support",.25f,"Internal tissue support multiplier."));
            Global(SB.Core,Config.Bind("Skin response","Internal support",.5f,"Load-bearing internal support from zero to three."));
            Global(SB.BodyContact,Config.Bind("Collisions","Body collisions",true,"Other characters' bodies touch the soft skin and the skirt (torso, arms, legs, head, face and mouth, penis, breasts), and her own arms. Off: they pass through. Each character can override it in the panel. Applies immediately."));
            Global(SB.HandContact,Config.Bind("Collisions","Hand collisions",true,"Hands and fingers touch the soft skin and the skirt, her own and other characters'. Off: they pass through. Each character can override it in the panel. Applies immediately."));
            Global(SB.EnvironmentContact,Config.Bind("Collisions","Environment collisions",true,"Studio items, the ground and scenery touch the soft skin and the skirt. Off: they pass through. Each character can override it in the panel. Applies immediately."));
            ConfigEntry<bool> fingers=Config.Bind("Collisions","Detailed fingers",false,"Under maintenance: stays off in this version and comes back in a later one.");
            Global(SB.DetailedFingers,fingers);fingers.Value=false;fingers.SettingChanged+=delegate{if(fingers.Value)fingers.Value=false;};
            Global(SB.NippleHardness,Config.Bind("Skin response","Nipple hardness",.5f,new ConfigDescription("How firm the nipples are under a finger (0 to 1). 0: they flatten to about 60% of their height; 1: they hardly flatten and press into the breast instead. The areola stays as soft as the breast. Studio's own Nipple Stiffness still sets how erect they are. Applies immediately.",new AcceptableValueRange<float>(0f,1f))));
            Global(SB.DentSpread,Config.Bind("Skin response","Dent spread",.5f,new ConfigDescription("How far the skin around a press is pulled in with it (0 to 1). 0: a sharp mark where the finger touches. Each character can override it.",new AcceptableValueRange<float>(0f,1f))));
            Global(SB.NipplePull,Config.Bind("Skin response","Nipple pull",.3f,new ConfigDescription("How much skin around a nipple goes in with it when it is pushed into the breast (0 to 1). 1: as before 0.4.12. Each character can override it.",new AcceptableValueRange<float>(0f,1f))));
            Global(SB.Frequency,Config.Bind("Wiggle","Spring return",1.8f,"Inertial support spring frequency in hertz."));
            Global(SB.Settling,Config.Bind("Wiggle","Settling ratio",.55f,"Inertial support spring damping ratio."));
            Global(SB.Limit,Config.Bind("Wiggle","Surface deformation",.08f,"Maximum deformation relative to the native reference in metres."));
            Global(SB.Separation,Config.Bind("Skin response","Gentle breast separation",true,"Left and right breast do not overlap: where their animated shapes overlap they flatten against each other, and where something presses them together they meet."));
            Global(SB.SeparationGap,Config.Bind("Skin response","Separation gap",.005f,"Near-contact spacing in metres."));
            Global(SB.SeparationStrength,Config.Bind("Skin response","Separation strength",1f,"How much of the left and right breasts' own overlap (in their animated shape) is taken out: 0 = none, 0.5 and above = all of it."));
            softVolume=Config.Bind("Skin","Soft volume",true,"Enable the prepared native soft-volume response.");
            Global(SB.Bulk,Config.Bind("Skin response","Whole-breast freedom",.95f,"How freely each breast moves as a whole on its attachment: 0 holds every point in place, 0.95 is loose."));
            Global(SB.OnePiece,Config.Bind("Skin response","Lift as one piece more",0f,"A breast lifted or pulled by a hand comes along whole: 0 = normal, 1 = twice as strong."));
            ConfigEntry<int> responseModel=Config.Bind("Solver","Response model",0,"Soft response the skin settings were tuned for. Older settings move to the current defaults once.");
            if(responseModel.Value<C2MaterialProfile.ResponseModel)
            {
                foreach(SB setting in new[]{SB.Damping,SB.Elasticity,SB.Support,SB.Core,SB.Frequency,SB.Settling})Set(null,setting,SBField.All[(int)setting].Default);
                responseModel.Value=C2MaterialProfile.ResponseModel;
                Note("Skin response moved to model "+C2MaterialProfile.ResponseModel+": softer defaults, whole-breast motion.");
            }
            ConfigEntry<int> settingsModel=Config.Bind("Solver","Settings model",0,"Where the skin settings are kept. Older versions kept them in the shared paint file; they move here once.");
            if(settingsModel.Value<1)
            {
                MoveOldSettings();
                settingsModel.Value=1;
            }
            Mirror();
            StudioSaveLoadApi.RegisterExtraBehaviour<SBSceneData>(Guid);
            panel=SBPanel.Create(this);
            materialBrush=gameObject.AddComponent<C2MaterialBrush>();
            SBInputGuard.Install(delegate{return BlocksPointer;},delegate{return BlocksKeyboard;},Logger,null,delegate{return BlocksCamera;},delegate{return BlocksWheel;});
            if(!SBInputGuard.Ready)status=SBInputGuard.Status;
            Note(SBInputGuard.Status);
        }
        // Up to 0.4.8 the sliders came from the shared paint file, and "Breasts collide with each
        // other" and "Gentle breast separation" were two switches for the same thing.
        void MoveOldSettings()
        {
            Dictionary<string,float> saved=C2MaterialProfile.SavedSliders();
            string[] keys={"elasticity","support_strength","core_support","deformation_limit_m","wiggle_frequency_hz","wiggle_damping","damping_rate","gravity_scale","separation_enabled","separation_gap_m","separation_strength"};
            SB[] to={SB.Elasticity,SB.Support,SB.Core,SB.Limit,SB.Frequency,SB.Settling,SB.Damping,SB.Gravity,SB.Separation,SB.SeparationGap,SB.SeparationStrength};
            float value;
            if(saved!=null)for(int i=0;i<keys.Length;i++)if(saved.TryGetValue(keys[i],out value))Set(null,to[i],value);
            if(!Config.Bind("Solver","Breasts collide with each other",true,"Not used any more: see Gentle breast separation.").Value)Set(null,SB.Separation,0f);
        }
        // After every plugin is loaded.
        void Start(){if(!closed){C2ShapeEditorCompat.Install(Logger);C2JellyCompat.Install(Logger);}}
        void Update()
        {
            if(closed)return;
            SBCapsuleEdits.Flush(false);
            for(int i=bodies.Count-1;SBBuild.Test&&i>=0;--i)if(SBBuild.ReleasedRuns(bodies[i].Actor))
            {string who=Name(bodies[i].Actor);DisableCharacter(bodies[i].Actor);status="Turned off for "+who+": the released version was turned on.";Note(status);break;}
            C2CharacterContactMeshes.InspectAll=C2BoneCapsules.InspectAll=diagnosticMode.Value&&diagnosticColliders.Value;
            // Raw reading keeps our own configured toggle usable while the panel
            // isolates other BepInEx shortcut queries.
            C2MaterialBrush.SizeKey=paintSize.Value;C2MaterialBrush.StrengthKey=paintStrength.Value;C2MaterialBrush.SwapKey=paintSwap.Value;
            C2MaterialBrush.UndoKeys=paintUndo.Value;C2MaterialBrush.RedoKeys=paintRedo.Value;
            KeyboardShortcut key=shortcut.Value;
            bool pressed=key.MainKey!=KeyCode.None&&Input.GetKeyDown(key.MainKey);
            if(pressed)foreach(KeyCode modifier in key.Modifiers)if(!Input.GetKey(modifier)){pressed=false;break;}
            if(pressed&&!(panel!=null&&panel.TextEntryActive))Visible=!Visible;
            if(panel!=null)panel.Tick();
        }
        // Soft-body characters meet breast to breast: each gets the others' displayed breast skin
        // (and their bust capsules are dropped, the skin replaces them).
        readonly List<float[]> peerSurfaceVertices=new List<float[]>(),peerVertexScratch=new List<float[]>();
        readonly List<int[]> peerSurfaceTriangles=new List<int[]>(),peerTriangleScratch=new List<int[]>();
        readonly List<ActiveBody> peerOwners=new List<ActiveBody>();
        void ExchangeBreastSurfaces()
        {
            peerSurfaceVertices.Clear();peerSurfaceTriangles.Clear();peerOwners.Clear();C2BoneCapsules.SoftPeers.Clear();
            foreach(ActiveBody body in bodies)
            {
                float[] v;int[] t;
                if(body.Contact.GlobalEmpty||!body.Contact.PeerSurface(out v,out t))continue;
                peerSurfaceVertices.Add(v);peerSurfaceTriangles.Add(t);peerOwners.Add(body);C2BoneCapsules.SoftPeers.Add(body.Actor);
            }
            foreach(ActiveBody body in bodies)
            {
                peerVertexScratch.Clear();peerTriangleScratch.Clear();
                for(int i=0;i<peerOwners.Count;i++)
                    if(!ReferenceEquals(peerOwners[i],body)){peerVertexScratch.Add(peerSurfaceVertices[i]);peerTriangleScratch.Add(peerSurfaceTriangles[i]);}
                body.Contact.SetPeerSurfaces(peerVertexScratch,peerTriangleScratch);
            }
        }
        // Left and right breast meeting: each character's setting, but with two simulated
        // characters it is off unless allowed there (after the warning) for as long as they stay.
        internal bool multiBreastCollision;
        internal int SimulatedCharacters{get{int n=0;foreach(ActiveBody b in bodies)if(!b.Contact.NoBreastBody)n++;return n;}}
        internal bool SeparationAllowed{get{return SimulatedCharacters<2||multiBreastCollision;}}
        void LateUpdate()
        {
            if(!closed){heldRoots.Clear();foreach(ActiveBody b in bodies)if(b.Contact.Settings.On(SB.Breasts))heldRoots.Add(b.Root);C2JellyCompat.Track(heldRoots);}
            if(closed||!IsActive)return;
            if(SimulatedCharacters<2)multiBreastCollision=false;
            for(int i=bodies.Count-1;i>=0;i--)
                if(!CharacterLive(bodies[i].Actor,bodies[i].Root))
                {DisableCharacter(bodies[i].Actor);return;}
            bool separation=SeparationAllowed;
            foreach(ActiveBody body in bodies)
            {
                body.Contact.Settings=Store.Resolve(body.Actor,separation);
                if(body.BustColliders!=null)body.BustColliders.Enabled=body.Contact.Settings.On(SB.Breasts)&&body.Contact.Settings.On(SB.HandsReach);
                // Skin detail is part of the mesh: changing it starts the characters again.
                if(body.Detail!=Detail(body.Contact.Settings)){RebuildCurrent("Skin detail changed.");return;}
                if(body.Lower!=body.Contact.Settings.Lower){RebuildCurrent("Butt and thighs switched.");return;}
            }
#if TESTVER
            long sceneStarted=System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            try
            {
                float dt=Mathf.Clamp(Time.deltaTime,0f,.1f);
                double time=Time.realtimeSinceStartup;long cohort=++nextCohort;
                C2SharedSceneCapture.BeginFrame(Time.frameCount);
                foreach(ActiveBody body in bodies)
                {
                    C2SharedSceneCapture.MarkOwnedActor(body.Slot,body.ActorId,body.Root);
                    if(body.BustColliders!=null)body.BustColliders.Tick();
                    // A character without a supported breast body (a male, say) has no soft skin
                    // for its environment to serve: skip its scene measurement entirely.
                    if(!body.Contact.NoBreastBody)body.World.Tick(dt,body.Root.position);
                    ConfigureContact(body.Contact,ReferenceEquals(body.Actor,actor));
                }
                frameContacts.Clear();bool captured=true;
                // Every exact follower write is removed before ANY native pose
                // is captured. No actor can observe a partner's display clone.
                foreach(ActiveBody body in bodies)
                    if(!body.Contact.PrepareGlobalFrame(dt,cohort,time,body.Slot,body.ActorId))captured=false;
                // A character with no supported breast body takes no part in the shared frame.
                foreach(ActiveBody body in bodies)if(!body.Contact.GlobalEmpty)frameContacts.Add(body.Contact);
                foreach(ActiveBody body in bodies)if(!body.Contact.GlobalEmpty&&!body.Contact.CaptureGlobalNative())captured=false;
                if(!captured)
                    foreach(ActiveBody body in bodies)body.Contact.HoldGlobalDisplay("Native capture pending; last valid skin and simulation retained");
                bool domainsReady=true;
                foreach(ActiveBody body in bodies)
                    if(!body.Contact.GlobalEmpty&&!body.Contact.RegisterGlobalCapture(body.Slot,body.ActorId,true))domainsReady=false;
                C2SharedSceneCapture.SealFrame();
                ExchangeBreastSurfaces();
                foreach(ActiveBody body in bodies)body.Contact.CaptureGlobalContacts();
                bool restoredDisplay;long accepted=C2GlobalHostPublication.Publish(frameContacts,out restoredDisplay);
                if(accepted>0)lastPublishedCohort=accepted;
                bool submit=captured&&domainsReady;
                if(submit)
                {
                    foreach(ActiveBody body in bodies)body.Contact.SubmitGlobalFrame();
                }
                bool invalid=false;foreach(ActiveBody body in bodies)if(body.Contact.GlobalDisplayInvalid)invalid=true;
                if(invalid)foreach(ActiveBody body in bodies)body.Contact.HoldGlobalDisplay("Incoming cohort rejected; last valid skin retained");
                cohortStatus=!captured?"Waiting for a complete character pose; skin retained":invalid||restoredDisplay?"Waiting for both results; skin retained":!domainsReady?"Preparing the shared breast model":
                    "Displayed complete frame "+lastPublishedCohort;
                foreach(ActiveBody body in bodies)body.Contact.FinishGlobalFrame();
                if(materialBrush!=null)materialBrush.Tick(contact,paintMode,panel!=null&&panel.PointerBlocked,panel!=null&&panel.TextEntryActive,PaintFor==null?null:Store.Edit(PaintFor));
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
                foreach(ActiveBody body in bodies){try{body.Contact.LayerJiggle();}catch(Exception){}}
#if TESTVER
                sceneHostTicks+=System.Diagnostics.Stopwatch.GetTimestamp()-sceneStarted;
#endif
            }
        }
        void ConfigureContact(C2SkinContact target,bool focused)
        {
            target.Enabled=true;target.SetSoftVolume(softVolume.Value);
            focused|=panel!=null&&panel.Everyone; // Inspection: the one whose tab is open, or all of them
            target.SetDiagnosticOptions(DiagnosticMode,diagnosticPaused,diagnosticStepRequest,focused&&DiagnosticShowMesh,focused&&DiagnosticShowPins,focused&&DiagnosticShowColliders);
        }
        static int Detail(SBSettings settings){return settings.On(SB.Breasts)?Parts(settings[SB.SkinDetail]):0;}
        // Parts each breast triangle is split in, from the stored setting (SBField).
        internal static int Parts(float stored){int v=Mathf.RoundToInt(stored);return v>=3?4:v>=1?2:0;}
        internal bool EnableCharacter(OCIChar selected)
        {
            if(closed||!isActiveAndEnabled){status="Studio Soft Body is unavailable.";return false;}
            if(!SBInputGuard.Ready){status=SBInputGuard.Status;Note(status);return false;}
            if(selected==null||selected.charInfo==null||!CharacterLive(selected,selected.charInfo.transform))
            {status="Select a live character in the Studio workspace first.";return false;}
            if(IsCharacterActive(selected)){FocusCharacter(selected);return true;}
            if(SBBuild.ReleasedRuns(selected)){status="The released version is on for "+Name(selected)+". Turn it off there first.";Note(status);return false;}
            if(bodies.Count>=2){status="Two active characters maximum. Disable a character before adding another.";return false;}
            try
            {
                List<OCIChar> requested=new List<OCIChar>();foreach(ActiveBody body in bodies)requested.Add(body.Actor);requested.Add(selected);
                RebuildBodies(requested,selected);
                status="Enabled "+bodies.Count+"/2: "+ActiveNames+".";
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
            if(materialBrush!=null)materialBrush.Tick(null,false,true,true,null);
            contact=null;actor=null;diagnosticPaused=false;diagnosticStepRequest=0;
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
                        PaintMode=false;actor=body.Actor;contact=body.Contact;
                    }
                    return true;
                }
            return false;
        }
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
            PaintMode=false;contact=null;actor=null;
            DisposeBodies();lastPublishedCohort=0;cohortStatus="Preparing both characters together";
            if(requested.Count>2)throw new InvalidOperationException("Two active characters maximum");
            string[] keys=new string[requested.Count];
            for(int i=0;i<requested.Count;i++)keys[i]=CharacterId(requested[i])+":"+requested[i].charInfo.GetInstanceID();
            for(int i=0;i<requested.Count;i++)
            {
                OCIChar value=requested[i];Transform root=value.charInfo.transform;
                if(!CharacterLive(value,root))throw new InvalidOperationException("Character was removed during membership change");
                ActiveBody body=new ActiveBody {Actor=value,Root=root,ActorId=CharacterId(value),Slot=i};bodies.Add(body);
                body.BustColliders=new C2BustColliderFilter(root);
                body.World=new C2Environment(value);
                body.Contact=new C2SkinContact(value,root);
                body.Contact.Settings=Store.Resolve(value,requested.Count<2||multiBreastCollision);body.Detail=Detail(body.Contact.Settings);body.Lower=body.Contact.Settings.Lower;
                body.Contact.SetBackendFactory(C2NativeRuntime.CreateFactory(body.Detail,body.Lower));
                body.Contact.SetEnvironment(body.World);ConfigureContact(body.Contact,ReferenceEquals(value,focus));
            }
            if(bodies.Count>0)FocusCharacter(focus??bodies[0].Actor);
        }
        void DisposeBodies()
        {
            // Followers and private mesh leases must be released before worlds.
            foreach(ActiveBody body in bodies)try{if(body.BustColliders!=null)body.BustColliders.Restore();}catch(Exception error){Logger.LogError("Breast bone colliders: "+error);}
            foreach(ActiveBody body in bodies)try{if(body.Contact!=null)body.Contact.Dispose();}catch(Exception error){Logger.LogError("Mesh restoration: "+error);}
            foreach(ActiveBody body in bodies)try{if(body.World!=null)body.World.Dispose();}catch(Exception error){Logger.LogError("Contact cleanup: "+error);}
            bodies.Clear();frameContacts.Clear();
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
        // For the panel: "0.33 l each, small volume, 5.4 ms", or why there is nothing to show.
        internal string BodyLine(OCIChar value)
        {
            foreach(ActiveBody body in bodies)
                if(ReferenceEquals(body.Actor,value))
                {
                    if(body.Contact.NoBreastBody)return "No supported breasts on this body";
                    C2FastSoftBackend solver=body.Contact.Solver;
                    SBSettings s=body.Contact.Settings;bool breasts=s.On(SB.Breasts);
                    if(!breasts&&!s.Lower)return s.On(SB.Garments)&&s.On(SB.Skirts)?"Only the skirt":"Nothing is soft: turn on breasts, butt or thighs";
                    if(solver==null||breasts&&solver.Litres<=0f)return "On, waiting for a touch to measure";
                    return (breasts?solver.Litres.ToString("F2",System.Globalization.CultureInfo.InvariantCulture)+" l per breast, "+(solver.Small?"small":"large")+" volume, ":"Breasts off, ")+
                        (solver.Resting?"resting":solver.Milliseconds.ToString("F1",System.Globalization.CultureInfo.InvariantCulture)+" ms");
                }
            return "Soft body is off";
        }
        // The characters the panel offers: simulated, selected, or with settings of their own.
        internal void PanelCharacters(OCIChar selected,OCIChar shown,List<OCIChar> list)
        {
            list.Clear();if(!Studio.Studio.IsInstance()||Studio.Studio.Instance.dicObjectCtrl==null)return;
            foreach(var row in Studio.Studio.Instance.dicObjectCtrl)
            {
                OCIChar value=row.Value as OCIChar;
                if(value!=null&&value.charInfo!=null&&(ReferenceEquals(value,selected)||ReferenceEquals(value,shown)||IsCharacterActive(value)||Store.Find(value).OwnCount>0))list.Add(value);
            }
        }
        internal static OCIChar Selected()
        {try{foreach(OCIChar value in StudioAPI.GetSelectedCharacters())return value;}catch{}return null;}
        internal static string Name(OCIChar value)
        {try{return value!=null&&value.charInfo!=null?value.charInfo.chaFile.parameter.fullname:"None";}catch{return "Unknown character";}}
        internal string StatusJson()
        {
            string members="";
            foreach(ActiveBody body in bodies)
                members+=(members.Length==0?"":",")+"{\"id\":"+body.ActorId+",\"slot\":"+body.Slot+",\"name\":\""+Escape(Name(body.Actor))+
                    "\",\"focused\":"+ReferenceEquals(body.Actor,actor).ToString().ToLowerInvariant()+",\"physics\":\""+Escape(body.Contact.Line)+"\"}";
            return "{\"available\":true,\"version\":\""+Version+"\",\"active\":"+IsActive.ToString().ToLowerInvariant()+
                ",\"activeCharacter\":\""+Escape(ActiveName)+"\",\"maxActiveCharacters\":2,\"activeCount\":"+bodies.Count+",\"characters\":["+members+"],\"panelVisible\":"+Visible.ToString().ToLowerInvariant()+
                ",\"status\":\""+Escape(status)+"\",\"cohort\":\""+Escape(cohortStatus)+"\",\"lastPublishedCohort\":"+lastPublishedCohort+
                ",\"sharedMaterial\":false,\"physics\":\""+Escape(contact==null?"Inactive":contact.Line)+"\"}";
        }
        // Into the session log only, not into BepInEx's.
        internal static void LogQuiet(string message){SBPlugin p=Instance;if(p!=null)p.Note(message);}
        void Note(string message)
        {try{if(sessionLog!=null)sessionLog.WriteLine(DateTime.UtcNow.ToString("o")+" "+message);}catch{}}
        static string Escape(string value){return (value??"").Replace("\\","\\\\").Replace("\"","\\\"").Replace("\r"," ").Replace("\n"," ");}
        void OnDisable(){if(panel!=null)panel.SetOwnerEnabled(false);if(!closed)DisableCharacter("Studio Soft Body disabled; original meshes restored.");}
        void OnEnable(){if(panel!=null)panel.SetOwnerEnabled(true);}
        void OnDestroy()
        {
            SBCapsuleEdits.Flush(true);
            if(closed)return;closed=true;DisableCharacter("Studio Soft Body closed.");SBInputGuard.Dispose();C2ShapeEditorCompat.Dispose();C2JellyCompat.Dispose();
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
        // Settings by name (see SBField); actor null is the global setting. Lengths are in metres, switches 0 or 1.
        public static float GetSetting(OCIChar actor,string key)
        {int f=SBField.Find(key);return SBPlugin.Instance==null||f<0?Single.NaN:SBPlugin.Instance.Get(actor,(SB)f);}
        public static bool SetSetting(OCIChar actor,string key,float value)
        {int f=SBField.Find(key);if(SBPlugin.Instance==null||f<0)return false;SBPlugin.Instance.Set(actor,(SB)f,value);return true;}
        public static bool UseGlobalSettings(OCIChar actor)
        {if(SBPlugin.Instance==null||actor==null)return false;SBPlugin.Instance.Store.Remove(actor);return true;}
        public static void OpenPanel(){if(SBPlugin.Instance!=null)SBPlugin.Instance.Visible=true;}
        public static string Status(){return SBPlugin.Instance==null?"{\"available\":false}":SBPlugin.Instance.StatusJson();}
        public static bool IsActive(OCIChar actor){return actor!=null&&SBPlugin.Instance!=null&&SBPlugin.Instance.IsCharacterActive(actor);}
        public static bool BlocksPointer(){return SBPlugin.Instance!=null&&SBPlugin.Instance.BlocksPointer;}
        public static bool BlocksKeyboard(){return SBPlugin.Instance!=null&&SBPlugin.Instance.BlocksKeyboard;}
    }
}

