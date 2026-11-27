using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace StudioSoftBody
{
    internal sealed class SBPanel : MonoBehaviour, IDisposable
    {
        SBPlugin owner;
        Canvas canvas;
        RectTransform window;
        Text selection,state,cohortState,diagnosticRunLabel,diagnosticState,skinState,materialState,weightState,paintState;
        Button enable,disable,diagnosticRun,diagnosticStep;
        GameObject[] skinPages;
        Button[] skinNavigation;
        Font font;
        float refresh;
        bool syncingSkinControls,pointerCapture,disposed;
        int closeFrame=-1;
        readonly Color ink=new Color(.88f,.92f,.95f),muted=new Color(.60f,.69f,.75f),accent=new Color(.18f,.66f,.66f);
        readonly List<SkinToggleBinding> skinToggles=new List<SkinToggleBinding>();
        readonly List<SkinSliderBinding> skinSliders=new List<SkinSliderBinding>();
        SkinSliderBinding paintTargetBinding;
        sealed class SkinToggleBinding {internal Toggle Toggle;internal Func<bool> Read;}
        sealed class SkinSliderBinding
        {internal Slider Slider;internal Text Label;internal string Title,Unit,Format;internal Func<float> Read;}
        internal bool TextEntryActive
        {
            get
            {
                if(Studio.Studio.IsInstance()&&Studio.Studio.Instance.isInputNow)return true;
                EventSystem events=EventSystem.current;
                GameObject focused=events==null?null:events.currentSelectedGameObject;
                InputField field=focused==null?null:focused.GetComponent<InputField>();
                return field!=null&&field.isFocused;
            }
        }
        internal bool PointerBlocked
        {
            get
            {
                if(disposed||window==null||owner==null||!owner.isActiveAndEnabled){pointerCapture=false;return false;}
                bool held=Input.GetMouseButton(0)||Input.GetMouseButton(1)||Input.GetMouseButton(2);
                if(!held)pointerCapture=false;
                if(closeFrame==Time.frameCount)return true;
                if(!owner.Visible)return pointerCapture;
                bool over=RectTransformUtility.RectangleContainsScreenPoint(window,Input.mousePosition,null);
                if(over&&(Input.GetMouseButtonDown(0)||Input.GetMouseButtonDown(1)||Input.GetMouseButtonDown(2)))pointerCapture=true;
                return over||pointerCapture;
            }
        }
        internal bool KeyboardBlocked
        {
            get
            {
                if(disposed||owner==null||!owner.isActiveAndEnabled)return false;
                if(TextEntryActive||PointerBlocked)return true;
                EventSystem events=EventSystem.current;
                GameObject selected=events==null?null:events.currentSelectedGameObject;
                return owner.Visible&&selected!=null&&window!=null&&selected.transform.IsChildOf(window);
            }
        }
        internal void BlockClosingFrame(){closeFrame=Time.frameCount;}
        internal static SBPanel Create(SBPlugin plugin)
        {
            GameObject go=new GameObject("Studio Soft Body interface",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster),typeof(SBPanel));
            DontDestroyOnLoad(go);SBPanel result=go.GetComponent<SBPanel>();result.owner=plugin;result.Build();return result;
        }
        void Build()
        {
            canvas=GetComponent<Canvas>();canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.sortingOrder=32762;
            GetComponent<CanvasScaler>().uiScaleMode=CanvasScaler.ScaleMode.ConstantPixelSize;
            font=Resources.GetBuiltinResource<Font>("Arial.ttf");
            window=Box(transform,"Studio Soft Body window",new Color(.075f,.095f,.12f,.98f),0,0,370,576);
            window.anchoredPosition=new Vector2(Mathf.Max(0,Screen.width-400),-90);
            RectTransform header=Box(window,"Drag header",new Color(.10f,.15f,.19f),0,0,370,58);
            SBPanelDrag drag=header.gameObject.AddComponent<SBPanelDrag>();drag.Window=window;
            Label(header,"STUDIO SOFT BODY",18,10,290,25,18,ink,FontStyle.Bold);
            Label(header,SBPlugin.Version+"  /  "+owner.ShortcutLabel+" to hide",18,37,290,17,11,muted);
            MakeButton(header,"×",330,13,27,28,delegate{owner.Visible=false;},new Color(.18f,.22f,.27f));
            selection=Label(window,"",18,68,334,58,12,ink,FontStyle.Bold);
            enable=MakeButton(window,"Enable selected",18,132,164,31,delegate{owner.EnableSelected();},accent);
            disable=MakeButton(window,"Disable focused",188,132,164,31,delegate{owner.DisableFocused();},new Color(.22f,.25f,.29f));
            MakeButton(window,"Focus selected",18,168,164,27,delegate{owner.FocusSelected();},new Color(.13f,.23f,.27f));
            MakeButton(window,"Disable all / restore",188,168,164,27,delegate{owner.DisableCharacter("Disabled all characters; original meshes restored.");},new Color(.22f,.25f,.29f));
            state=Label(window,"",18,202,334,23,11,muted);
            state.supportRichText=false;
            cohortState=Label(window,"",18,227,334,20,10,muted);cohortState.supportRichText=false;
            RectTransform content=Box(window,"Skin controls",new Color(0,0,0,0),18,254,334,281);
            BuildSkin(content);
            Label(window,"2 active maximum / Breast bank / Shared material and map",18,550,334,17,10,muted);
            Tick();
        }
        void BuildSkin(Transform p)
        {
            string[] names={"Inspect","Response","Weight","Spring","Contact","Paint"};
            float[] widths={50f,61f,49f,49f,58f,47f};float navigationX=0f;
            skinPages=new GameObject[names.Length];skinNavigation=new Button[names.Length];
            for(int i=0;i<names.Length;i++)
            {
                int page=i;
                skinNavigation[i]=MakeButton(p,names[i],navigationX,0,widths[i],27,delegate{SelectSkinPage(page);},new Color(.13f,.23f,.27f));
                navigationX+=widths[i]+4f;
                Text navigationLabel=skinNavigation[i].GetComponentInChildren<Text>();
                navigationLabel.fontSize=10;navigationLabel.horizontalOverflow=HorizontalWrapMode.Overflow;
                RectTransform content=Box(p,"Skin "+names[i],new Color(0,0,0,0),0,32,334,249);
                skinPages[i]=content.gameObject;
            }
            BuildSkinInspection(skinPages[0].transform);
            BuildSkinResponse(skinPages[1].transform);
            BuildSkinWeight(skinPages[2].transform);
            BuildSkinSpring(skinPages[3].transform);
            BuildSkinContact(skinPages[4].transform);
            BuildSkinPainting(skinPages[5].transform);
            SelectSkinPage(0);RefreshSkinControls();
        }
        void BuildSkinInspection(Transform p)
        {
            AddSkinToggle(p,"Focused breast simulation",0,0,334,delegate{return owner.BodyDeformation;},delegate(bool v){owner.BodyDeformation=v;});
            AddSkinToggle(p,"Inspection mode (shared timing)",0,29,334,delegate{return owner.DiagnosticMode;},delegate(bool v){owner.DiagnosticMode=v;});
            diagnosticRun=MakeButton(p,"Pause",0,62,106,28,delegate{
                owner.DiagnosticPaused=!owner.DiagnosticPaused;RefreshSkinControls();},new Color(.13f,.23f,.27f));
            diagnosticRunLabel=diagnosticRun.GetComponentInChildren<Text>();
            diagnosticStep=MakeButton(p,"One step",114,62,106,28,delegate{
                owner.DiagnosticStep();RefreshSkinControls();},new Color(.13f,.23f,.27f));
            MakeButton(p,"Restart",228,62,106,28,delegate{owner.RestartInspection();},new Color(.13f,.23f,.27f));
            AddSkinToggle(p,"Hold Companion pose (optional)",0,94,334,delegate{return owner.DiagnosticFreezePose;},delegate(bool v){owner.DiagnosticFreezePose=v;});
            AddSkinToggle(p,"Wireframe",0,125,164,delegate{return owner.DiagnosticShowMesh;},delegate(bool v){owner.DiagnosticShowMesh=v;});
            AddSkinToggle(p,"Pins",170,125,164,delegate{return owner.DiagnosticShowPins;},delegate(bool v){owner.DiagnosticShowPins=v;});
            AddSkinToggle(p,"Contact shapes",0,155,334,delegate{return owner.DiagnosticShowColliders;},delegate(bool v){owner.DiagnosticShowColliders=v;});
            Label(p,"Native animation, FK and IK remain available.",0,186,334,15,10,muted);
            diagnosticState=Label(p,"",0,205,334,21,9,ink);diagnosticState.supportRichText=false;
            skinState=Label(p,"",0,228,334,21,9,muted);skinState.supportRichText=false;
        }
        void BuildSkinResponse(Transform p)
        {
            Label(p,"Shared response for active characters.",0,0,334,27,11,ink);
            AddSkinSlider(p,"Damping",34,0f,40f,delegate{return owner.LiveDamping;},delegate(float v){owner.LiveDamping=v;},"","F1","Higher settles sooner.");
            AddSkinSlider(p,"Elasticity",104,.1f,2f,delegate{return owner.LiveElasticity;},delegate(float v){owner.LiveElasticity=v;},"x","F2","Higher = firmer.");
            MakeButton(p,"Save",0,176,334,29,delegate{owner.SavePaint();},new Color(.13f,.23f,.27f));
            materialState=Label(p,"",0,213,334,36,10,muted);materialState.supportRichText=false;
        }
        void BuildSkinContact(Transform p)
        {
            AddSkinToggle(p,"Gentle breast separation",0,0,334,delegate{return owner.GentleSeparation;},delegate(bool v){owner.GentleSeparation=v;});
            AddSkinSlider(p,"Near-contact spacing",37,.5f,5f,delegate{return owner.SeparationGap;},delegate(float v){owner.SeparationGap=v;}," mm","F1","A small space between the two surfaces.");
            AddSkinSlider(p,"Separation strength",111,0f,1f,delegate{return owner.SeparationStrength;},delegate(float v){owner.SeparationStrength=v;},"","F2","How much of the breasts' own overlap is taken out; 0.5 and above: all of it.");
            MakeButton(p,"Save",0,185,334,28,delegate{owner.SavePaint();},new Color(.13f,.23f,.27f));
            Label(p,"Keeps the breasts apart where they overlap or are pressed together.",0,221,334,26,10,muted);
        }
        void BuildSkinWeight(Transform p)
        {
            Label(p,"Shared weight and tissue support.",0,0,334,16,11,ink);
            AddSkinSlider(p,"Gravity",16,0f,2f,delegate{return owner.LiveGravity;},delegate(float v){owner.LiveGravity=v;}," g","F2","");
            AddSkinSlider(p,"Tissue support",58,.25f,4f,delegate{return owner.LiveSupport;},delegate(float v){owner.LiveSupport=v;},"x","F2","");
            AddSkinSlider(p,"Internal support",100,0f,3f,delegate{return owner.LiveCoreSupport;},delegate(float v){owner.LiveCoreSupport=v;},"x","F2","");
            AddSkinSlider(p,"Whole-breast freedom",142,0f,.95f,delegate{return owner.LiveBulkFreedom;},delegate(float v){owner.LiveBulkFreedom=v;},"","F2","");
            MakeButton(p,"Save",0,190,334,26,delegate{owner.SavePaint();},new Color(.13f,.23f,.27f));
            weightState=Label(p,"",0,221,334,28,10,muted);weightState.supportRichText=false;
        }
        void BuildSkinPainting(Transform p)
        {
            AddSkinToggle(p,"Paint focused skin (shared map)",0,0,334,delegate{return owner.PaintMode;},delegate(bool v){owner.PaintMode=v;});
            AddSkinToggle(p,"Paint elasticity (off: damping)",0,29,334,delegate{return owner.PaintElasticity;},delegate(bool v){owner.PaintElasticity=v;});
            AddSkinSlider(p,"Brush radius",63,.005f,.15f,delegate{return owner.PaintRadius;},delegate(float v){owner.PaintRadius=v;}," m","F3","");
            paintTargetBinding=AddSkinSlider(p,"Damping value",108,0f,1f,delegate{return owner.PaintTarget;},delegate(float v){owner.PaintTarget=v;},"","F2","");
            MakeButton(p,"Fill",0,156,164,26,delegate{owner.FillPaint();},new Color(.13f,.23f,.27f));
            MakeButton(p,"Save",170,156,164,26,delegate{owner.SavePaint();},new Color(.13f,.23f,.27f));
            Button edit=MakeButton(p,"Edit mesh / bake (Blender)",0,188,218,30,delegate{owner.OpenMeshWorkshop();},new Color(.13f,.23f,.27f));
            Button load=MakeButton(p,"Load baked mesh",224,188,110,30,delegate{owner.ReloadBakedMesh();},new Color(.13f,.23f,.27f));
            edit.GetComponentInChildren<Text>().fontSize=11;load.GetComponentInChildren<Text>().fontSize=11;
            paintState=Label(p,"",0,224,334,24,10,muted);paintState.supportRichText=false;
        }
        void BuildSkinSpring(Transform p)
        {
            AddSkinSlider(p,"Spring return (Hz)",0,1f,8f,delegate{return owner.LiveWiggleFrequency;},delegate(float v){owner.LiveWiggleFrequency=v;},"","F2","");
            AddSkinSlider(p,"Settling (ratio)",44,.25f,2f,delegate{return owner.LiveWiggleDamping;},delegate(float v){owner.LiveWiggleDamping=v;},"","F2","");
            AddSkinSlider(p,"Bone travel (mm)",88,1f,25f,delegate{return owner.LiveWiggleTravel;},delegate(float v){owner.LiveWiggleTravel=v;},"","F1","");
            AddSkinSlider(p,"Bone angle (deg)",132,0f,25f,delegate{return owner.LiveWiggleAngle;},delegate(float v){owner.LiveWiggleAngle=v;},"","F1","");
            AddSkinSlider(p,"Surface deformation (mm)",176,5f,80f,delegate{return owner.LiveDeformationLimit;},delegate(float v){owner.LiveDeformationLimit=v;},"","F1","");
            MakeButton(p,"Save",0,226,334,23,delegate{owner.SavePaint();},new Color(.13f,.23f,.27f));
        }
        void SelectSkinPage(int index)
        {
            if(skinPages!=null)for(int i=0;i<skinPages.Length;i++)
            {
                skinPages[i].SetActive(i==index);
                skinNavigation[i].GetComponent<Image>().color=i==index?accent:new Color(.13f,.23f,.27f);
            }
            refresh=0;
        }
        SkinSliderBinding AddSkinSlider(Transform p,string title,float y,float min,float max,Func<float> read,Action<float> write,string unit,string format,string hint)
        {
            Text label=Label(p,"",0,y,334,18,12,ink);
            bool hasHint=!String.IsNullOrEmpty(hint);
            if(hasHint)Label(p,hint,0,y+20,334,15,10,muted);
            RectTransform area=Box(p,title+" slider",new Color(0,0,0,0),0,y+(hasHint?35:20),334,24);
            RectTransform track=Box(area,"Track",new Color(.19f,.26f,.31f),0,9,334,6);
            Slider slider=area.gameObject.AddComponent<Slider>();slider.minValue=min;slider.maxValue=max;slider.value=read();
            RectTransform fill=Box(track,"Fill",accent,0,0,334,6);Stretch(fill);
            RectTransform handle=Box(area,"Handle",ink,0,4,15,16);
            slider.fillRect=fill;slider.handleRect=handle;slider.targetGraphic=handle.GetComponent<Image>();slider.direction=Slider.Direction.LeftToRight;
            SkinSliderBinding binding=new SkinSliderBinding { Slider=slider,Label=label,Title=title,Unit=unit,Format=format,Read=read };
            skinSliders.Add(binding);
            slider.onValueChanged.AddListener(delegate(float value){
                if(syncingSkinControls)return;
                write(value);refresh=0;RefreshSkinControls();
            });
            return binding;
        }
        void AddSkinToggle(Transform p,string title,float x,float y,float width,Func<bool> read,Action<bool> write)
        {
            RectTransform line=Box(p,title,new Color(0,0,0,0),x,y,width,29);
            RectTransform checkBox=Box(line,"Box",new Color(.18f,.25f,.29f),0,3,23,23);
            RectTransform mark=Box(checkBox,"Checked",accent,5,5,13,13);
            Toggle toggle=line.gameObject.AddComponent<Toggle>();toggle.targetGraphic=checkBox.GetComponent<Image>();
            toggle.graphic=mark.GetComponent<Image>();toggle.isOn=read();
            Label(line,title,34,4,width-34,23,13,ink);
            skinToggles.Add(new SkinToggleBinding { Toggle=toggle,Read=read });
            toggle.onValueChanged.AddListener(delegate(bool value){
                if(syncingSkinControls)return;
                write(value);refresh=0;RefreshSkinControls();
            });
        }
        void RefreshSkinControls()
        {
            if(owner==null)return;
            syncingSkinControls=true;
            try
            {
                for(int i=0;i<skinToggles.Count;i++)
                {
                    SkinToggleBinding binding=skinToggles[i];bool value=binding.Read();
                    if(binding.Toggle.isOn!=value)binding.Toggle.isOn=value;
                }
                for(int i=0;i<skinSliders.Count;i++)
                {
                    SkinSliderBinding binding=skinSliders[i];
                    if(binding==paintTargetBinding)
                    {
                        binding.Slider.minValue=owner.PaintElasticity?.1f:0f;
                        binding.Slider.maxValue=owner.PaintElasticity?2f:1f;
                        binding.Title=owner.PaintElasticity?"Elasticity value":"Damping value";
                    }
                    float value=binding.Read();
                    if(Mathf.Abs(binding.Slider.value-value)>1e-5f)binding.Slider.value=value;
                    binding.Label.text=binding.Title+"  "+value.ToString(binding.Format)+binding.Unit;
                }
            }
            finally { syncingSkinControls=false; }
            bool available=owner.BodyDeformation&&owner.DiagnosticMode;
            if(diagnosticRun!=null)diagnosticRun.interactable=available;
            if(diagnosticRunLabel!=null)diagnosticRunLabel.text=owner.DiagnosticPaused?"Run":"Pause";
            if(diagnosticStep!=null)diagnosticStep.interactable=available&&owner.DiagnosticPaused;
            if(diagnosticState!=null)diagnosticState.text=CompactSkinStatus(owner.DiagnosticLine);
            if(skinState!=null)skinState.text=CompactSkinStatus(owner.SkinSummary);
            if(materialState!=null)materialState.text=CompactSkinStatus(owner.MaterialLine);
            if(weightState!=null)weightState.text=CompactSkinStatus(owner.MaterialLine);
            if(paintState!=null)paintState.text=CompactSkinStatus(owner.PaintLine);
        }
        static string CompactSkinStatus(string value)
        {
            if(String.IsNullOrEmpty(value))return "";
            value=value.Replace('\r',' ').Replace('\n',' ').Trim();
            return value.Length<=128?value:value.Substring(0,125)+"...";
        }
        internal void Tick()
        {
            if(disposed||owner==null)return;
            window.gameObject.SetActive(owner.Visible);
            if(!owner.Visible)return;
            if(Time.unscaledTime<refresh)return;refresh=Time.unscaledTime+.2f;
            selection.text="Selected: "+CompactName(owner.SelectedName,42)+"\nActive "+owner.ActiveCount+"/2: "+CompactName(owner.ActiveNames,40)+"\nFocus: "+CompactName(owner.ActiveName,42);
            enable.interactable=SBInputGuard.Ready;
            disable.interactable=owner.IsActive;
            state.text=CompactSkinStatus(SBInputGuard.Ready?owner.StatusLine:SBInputGuard.Status);
            cohortState.text=CompactSkinStatus(owner.CohortLine);
            RefreshSkinControls();
        }
        static string CompactName(string value,int maximum)
        {return value==null?"":value.Length<=maximum?value:value.Substring(0,maximum-3)+"...";}
        internal void SetOwnerEnabled(bool value){if(canvas!=null)canvas.enabled=value;if(!value)pointerCapture=false;}
        RectTransform Box(Transform p,string name,Color color,float x,float y,float width,float height)
        {
            GameObject go=new GameObject(name,typeof(RectTransform),typeof(Image));go.transform.SetParent(p,false);
            RectTransform r=go.GetComponent<RectTransform>();r.anchorMin=r.anchorMax=new Vector2(0,1);r.pivot=new Vector2(0,1);
            r.anchoredPosition=new Vector2(x,-y);r.sizeDelta=new Vector2(width,height);go.GetComponent<Image>().color=color;return r;
        }
        Text Label(Transform p,string value,float x,float y,float width,float height,int size,Color color,FontStyle style=FontStyle.Normal)
        {
            GameObject go=new GameObject("Label",typeof(RectTransform),typeof(Text));go.transform.SetParent(p,false);
            RectTransform r=go.GetComponent<RectTransform>();r.anchorMin=r.anchorMax=new Vector2(0,1);r.pivot=new Vector2(0,1);
            r.anchoredPosition=new Vector2(x,-y);r.sizeDelta=new Vector2(width,height);
            Text t=go.GetComponent<Text>();t.font=font;t.fontSize=size;t.color=color;t.text=value;t.fontStyle=style;t.raycastTarget=false;
            t.horizontalOverflow=HorizontalWrapMode.Wrap;t.verticalOverflow=VerticalWrapMode.Truncate;return t;
        }
        Button MakeButton(Transform p,string title,float x,float y,float width,float height,Action pressed,Color color)
        {
            RectTransform r=Box(p,title,color,x,y,width,height);Button b=r.gameObject.AddComponent<Button>();b.targetGraphic=r.GetComponent<Image>();
            Text label=Label(r,title,5,0,width-10,height,13,ink,FontStyle.Bold);label.alignment=TextAnchor.MiddleCenter;
            b.onClick.AddListener(delegate{pressed();refresh=0;});return b;
        }
        static void Stretch(RectTransform r){r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero;}
        public void Dispose(){if(disposed)return;disposed=true;pointerCapture=false;Destroy(gameObject);}
    }
    internal sealed class SBPanelDrag : MonoBehaviour,IBeginDragHandler,IDragHandler
    {
        internal RectTransform Window;
        public void OnBeginDrag(PointerEventData e){}
        public void OnDrag(PointerEventData e)
        {
            if(Window==null)return;Vector2 pos=Window.anchoredPosition+e.delta;
            pos.x=Mathf.Clamp(pos.x,0,Mathf.Max(0,Screen.width-Window.rect.width));
            pos.y=Mathf.Clamp(pos.y,-Mathf.Max(0,Screen.height-58),0);Window.anchoredPosition=pos;
        }
    }
}
