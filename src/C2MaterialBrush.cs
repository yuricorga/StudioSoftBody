using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

namespace StudioSoftBody
{
    // Numeric mask editor only: no mesh, bone, collider or pose mutation.
    public sealed class C2MaterialBrush : MonoBehaviour
    {
        C2DeformationDebugFrame frame;
        readonly HashSet<int> boundary=new HashSet<int>();
        readonly List<int> ids=new List<int>();
        readonly List<float> weights=new List<float>();
        float[] mask;
        Material material;
        Camera view;
        bool active,elastic,hasHit;
        Vector3 hit,normal;
        float radius=.04f;
        internal string Status="Paint is off.";
        internal void Tick(C2DeformationDebugFrame value,bool enabled,bool elasticity,float brushRadius,float target,float strength,bool blocked,SBCharacter own)
        {
            frame=value;active=enabled;elastic=elasticity;radius=Mathf.Clamp(brushRadius,.005f,.2f);
            hasHit=false;if(!enabled){Status="Paint is off.";return;}
            view=Camera.main;
            if(Studio.Studio.IsInstance()&&Studio.Studio.Instance.cameraCtrl!=null)
            {Camera camera=Studio.Studio.Instance.cameraCtrl.GetComponent<Camera>();if(camera!=null)view=camera;}
            if(frame==null||frame.WorldNodes==null||frame.Triangles==null||view==null||!C2MaterialProfile.Ready)
            {Status="Waiting for the simulation mesh.";return;}
            mask=Mask(own);
            boundary.Clear();foreach(int index in frame.Triangles)boundary.Add(index);
            if(blocked||EventSystem.current!=null&&EventSystem.current.IsPointerOverGameObject())
            {Status="Move the brush over the breast mesh.";return;}
            Ray ray=view.ScreenPointToRay(Input.mousePosition);float nearest=float.PositiveInfinity;
            int[] triangles=frame.Triangles;float[] vertices=frame.WorldNodes;
            for(int n=0;n+2<triangles.Length;n+=3)
            {
                Vector3 a=Point(vertices,triangles[n]),b=Point(vertices,triangles[n+1]),c=Point(vertices,triangles[n+2]);
                Vector3 outward=Vector3.Cross(b-a,c-a);
                if(Vector3.Dot(outward,ray.direction)>=0f)continue; // front-facing brush, no painting through the back
                Vector3 e=b-a,f=c-a,p=Vector3.Cross(ray.direction,f);float det=Vector3.Dot(e,p);
                if(Mathf.Abs(det)<1e-10f)continue;
                Vector3 from=ray.origin-a;float u=Vector3.Dot(from,p)/det;if(u<0f||u>1f)continue;
                Vector3 q=Vector3.Cross(from,e);float v=Vector3.Dot(ray.direction,q)/det;
                if(v<0f||u+v>1f)continue;float distance=Vector3.Dot(f,q)/det;
                if(distance<0f||distance>=nearest)continue;
                nearest=distance;hit=ray.GetPoint(distance);normal=outward.normalized;hasHit=true;
            }
            if(!hasHit){Status="Move the brush over the outer breast surface.";return;}
            if(Input.GetMouseButton(0))
            {
                ids.Clear();weights.Clear();
                foreach(int index in boundary)
                {
                    Vector3 offset=Point(vertices,index)-hit;float distance=offset.magnitude;
                    if(distance>=radius||Vector3.Dot(offset,normal)<-radius*.35f)continue;
                    float falloff=1f-distance/radius;falloff=falloff*falloff*(3f-2f*falloff);
                    ids.Add(index);weights.Add(falloff);
                }
                if(frame.PaintTo!=null)Spread();
                if(ids.Count>0)
                {
                    float amount=Mathf.Clamp(strength*Time.unscaledDeltaTime,0f,1f);
                    if(own!=null)C2MaterialProfile.Paint(own,ids.ToArray(),weights.ToArray(),target,amount,elastic);
                    else C2MaterialProfile.Paint(ids.ToArray(),weights.ToArray(),target,amount,elastic);
                    mask=Mask(own);
                }
                Status="Painting "+(elastic?"elasticity":"damping")+(own!=null?" on this character only.":" on the shared map.");
            }
            else Status="Hold left mouse to paint. Blue = low, red = high.";
            if(own==null&&Input.GetMouseButtonUp(0))C2MaterialProfile.Save();
        }
        // A map of its own, or the shared one.
        float[] Mask(SBCharacter own){float[] map=own==null?null:own.Map(elastic);return map!=null?map:C2MaterialProfile.CopyWeights(elastic);}
        // Points of the small volume to the points of the paint map they stand for.
        void Spread()
        {
            Dictionary<int,float> at=new Dictionary<int,float>();
            for(int i=0;i<ids.Count;i++)at[ids[i]]=weights[i];
            ids.Clear();weights.Clear();float w;
            for(int i=0;i<frame.PaintTo.Length;i++)if(at.TryGetValue(frame.PaintTo[i],out w)){ids.Add(i);weights.Add(w);}
        }
        static Vector3 Point(float[] a,int i){int n=i*3;return new Vector3(a[n],a[n+1],a[n+2]);}
        void OnRenderObject()
        {
            if(!active||frame==null||view==null||Camera.current!=view||mask==null)return;
            if(material==null)
            {
                Shader shader=Shader.Find("Hidden/Internal-Colored");if(shader==null)return;
                material=new Material(shader);material.hideFlags=HideFlags.HideAndDontSave;
                material.SetInt("_SrcBlend",5);material.SetInt("_DstBlend",10);material.SetInt("_Cull",0);
                material.SetInt("_ZWrite",0);material.SetInt("_ZTest",4);
            }
            if(!material.SetPass(0))return;GL.PushMatrix();GL.MultMatrix(Matrix4x4.identity);GL.Begin(GL.LINES);
            try
            {
                foreach(int index in boundary)
                {
                    if(index<0||index*3+2>=frame.WorldNodes.Length)continue;
                    int painted=frame.PaintOf!=null?frame.PaintOf[index]:index;if(painted>=mask.Length)continue;
                    float amount=elastic?Mathf.InverseLerp(.1f,2f,mask[painted]):mask[painted];
                    GL.Color(Color.Lerp(new Color(.1f,.3f,1f),new Color(1f,.15f,.1f),amount));
                    Vector3 p=Point(frame.WorldNodes,index);Vector3 r=view.transform.right*.0025f,u=view.transform.up*.0025f;
                    GL.Vertex(p-r);GL.Vertex(p+r);GL.Vertex(p-u);GL.Vertex(p+u);
                }
                if(hasHit)
                {
                    GL.Color(Color.white);Vector3 x=Vector3.Cross(normal,Mathf.Abs(normal.y)<.9f?Vector3.up:Vector3.right).normalized;
                    Vector3 y=Vector3.Cross(normal,x);Vector3 previous=hit+x*radius+normal*.002f;
                    for(int i=1;i<=48;i++)
                    {float angle=i*Mathf.PI*2f/48f;Vector3 next=hit+(x*Mathf.Cos(angle)+y*Mathf.Sin(angle))*radius+normal*.002f;GL.Vertex(previous);GL.Vertex(next);previous=next;}
                }
            }
            finally{GL.End();GL.PopMatrix();}
        }
        void OnDestroy(){if(material!=null)Destroy(material);}
    }
}
