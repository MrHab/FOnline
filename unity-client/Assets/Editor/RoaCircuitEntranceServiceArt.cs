using System;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaCircuitEntranceArt
    {
        // These pivots are the existing service bay and roof anchors, not the front door anchor.
        // A removable roof carries the cap and its cable bends. Drops below the coping stay on the walls.
        private static void BuildServiceModules(Material[] materials)
        {
            void Module(string name,Action<GameObject> build)
            {
                var root=new GameObject(name);
                try {build(root);PrefabUtility.SaveAsPrefabAsset(root,Folder+name+".prefab");}
                finally {Object.DestroyImmediate(root);}
            }
            Module("CircuitServiceShell",root=>
            {
                var housing=new Shape();ServiceHousing(housing,root);housing.Save(root,"EquipmentEnclosure",materials);
                var machinery=new Shape();ServiceInterior(machinery);machinery.Save(root,"ServiceInterior",materials);
                var paving=new Shape();ServicePaving(paving);paving.Save(root,"ServiceApron",materials);
            });
            Module("CircuitServiceRoof",root=>
            {
                var s=new Shape();ServiceRoof(s);s.Save(root,"ServiceRoofSkin",materials);
            });
            Module("CircuitThroatRoof",root=>
            {
                var s=new Shape();ThroatRoof(s);s.Save(root,"ThroatRoofSkin",materials);
            });
        }

        private static void ServiceHousing(Shape s,GameObject root)
        {
            const float wallTop=2.85f;
            foreach(int side in new[]{-1,1})
            {
                float z=side*2.388f;
                s.Box(Finish.Painted,0,wallTop/2,z,5.94f,wallTop,.22f,.019f);
                Solid(root,P(0,wallTop/2,z),P(5.94f,wallTop,.22f));
                s.Box(Finish.Concrete,0,.15f,side*2.49f,5.95f,.28f,.093f,.013f);
                s.Box(Finish.Painted,side*2.855f,wallTop/2,0,.23f,wallTop,4.57f,.021f);
                Solid(root,P(side*2.855f,wallTop/2,0),P(.23f,wallTop,4.57f));
                s.Box(Finish.Concrete,side*2.963f,.15f,0,.098f,.28f,4.97f,.011f);
                foreach(float end in new[]{-2.385f,2.385f})
                {
                    s.Box(Finish.Painted,side*2.931f,1.43f,end,.14f,2.85f,.20f,.010f);
                    s.Box(Finish.Iron,side*2.987f,.12f,end,.071f,.21f,.223f,.006f);
                }
                s.Box(Finish.Seal,side*2.972f,1.49f,-.53f,.011f,2.65f,.019f);
                // Front shoulder beside the narrower throat. Seals the connection on oblique approaches.
                s.Box(Finish.Concrete,side*1.388f,1.41f,-2.492f,.19f,2.82f,.115f,.013f);
            }
            s.Box(Finish.Seal,-1.164f,1.53f,2.501f,.015f,2.55f,.014f);
            s.Box(Finish.Iron,-1.164f,1.28f,2.518f,.037f,2.53f,.022f,.003f);

            // Exhaust grille with pitched blades: open shadows are real geometry as the view turns.
            const float vx=1.43f,vy=1.39f;
            s.Box(Finish.Seal,vx,vy,2.512f,1.07f,.75f,.038f,.012f);
            foreach(float side in new[]{-1f,1f})
            {
                s.Box(Finish.Rust,vx+side*.533f,vy,2.547f,.047f,.78f,.077f,.004f);
                s.Box(Finish.Iron,vx,vy+side*.369f,2.547f,1.06f,.041f,.076f,.004f);
                foreach(float end in new[]{-1f,1f})RearBolt(s,vx+side*.511f,vy+end*.349f,2.588f,.016f);
            }
            for(int i=0;i<7;i++)
            {
                float y=vy-.304f+i*.099f;
                s.Quad(Finish.Iron,P(vx+.49f,y+.036f,2.526f),P(vx-.49f,y+.036f,2.526f),
                    P(vx-.49f,y-.017f,2.588f),P(vx+.49f,y-.017f,2.588f));
                s.Box(Finish.Rust,vx,y-.022f,2.586f,.982f,.014f,.012f);
            }

            // Flush maintenance hatch in a welded frame; the exterior has no second player entrance.
            const float hx=-.15f,hy=1.22f;
            s.Box(Finish.Rust,hx,hy,2.523f,.94f,1.36f,.064f,.013f);
            s.Box(Finish.Seal,hx,hy,2.553f,.86f,1.27f,.034f,.012f);
            s.Box(Finish.Enamel,hx,hy,2.585f,.817f,1.234f,.044f,.014f);
            foreach(float y in new[]{.85f,1.58f})
            {
                s.Box(Finish.Rust,hx+.41f,y,2.603f,.12f,.106f,.037f,.007f);
                s.Pipe(Finish.Galvanized,.016f,7,P(hx+.426f,y-.060f,2.631f),P(hx+.426f,y+.060f,2.631f));
            }
            s.Box(Finish.Iron,hx-.317f,hy,2.614f,.072f,.098f,.023f,.006f);
            s.Pipe(Finish.Galvanized,.013f,7,P(hx-.317f,hy,2.623f),P(hx-.317f,hy,2.665f),P(hx-.401f,hy-.024f,2.665f));
            foreach(float x in new[]{-.438f,.438f})foreach(float y in new[]{-.65f,.65f})RearBolt(s,hx+x,hy+y,2.552f,.014f);

            const float cx=-2.28f;
            s.Box(Finish.Concrete,cx,.19f,2.525f,.66f,.35f,.45f,.018f);
            s.Box(Finish.Iron,cx,.88f,2.543f,.56f,1.03f,.36f,.019f);
            Solid(root,P(cx,.80f,2.56f),P(.57f,1.24f,.36f));
            s.Box(Finish.Enamel,cx,.88f,2.736f,.526f,.968f,.047f,.011f);
            s.Box(Finish.Rust,cx,1.41f,2.55f,.584f,.039f,.391f,.004f);
            s.Box(Finish.Iron,cx+.177f,.90f,2.773f,.025f,.102f,.022f,.003f);
            for(int i=0;i<4;i++)s.Box(Finish.Iron,cx,.57f+i*.028f,2.765f,.285f,.012f,.019f,.002f);
            for(int i=0;i<4;i++)
            {
                float x=cx-.147f+i*.098f;
                s.Pipe(Finish.Rust,.045f,8,P(x,1.414f,2.593f),P(x,1.456f,2.593f));
                s.Pipe(Finish.Cable,.035f,8,P(x,1.443f,2.593f),P(x,2.695f,2.593f));
            }
            foreach(float y in new[]{1.73f,2.45f})
            {
                s.Box(Finish.Rust,cx,y,2.636f,.435f,.048f,.030f,.005f);
                foreach(float x in new[]{cx-.197f,cx+.197f})RearBolt(s,x,y,2.657f,.012f);
            }
        }

        private static void RearBolt(Shape s,float x,float y,float z,float radius)
            =>s.Pipe(Finish.Rust,radius,6,P(x,y,z-radius*.35f),P(x,y,z+radius*.55f));

        private static void ServiceInterior(Shape s)
        {
            s.Box(Finish.Paving,0,.014f,0,5.56f,.08f,4.60f);
            // Low-voltage cabinets on the shared duct. They become visible when the game cuts the roof away.
            for(int i=0;i<3;i++)
            {
                float x=-1.88f+i*.79f;
                s.Box(Finish.Iron,x,1.03f,1.89f,.75f,1.94f,.64f,.013f);
                s.Box(Finish.Enamel,x,1.03f,1.555f,.70f,1.87f,.052f,.012f);
                s.Box(Finish.Seal,x,1.57f,1.522f,.19f,.151f,.024f,.004f);
                s.Box(Finish.Galvanized,x,1.57f,1.506f,.13f,.092f,.015f);
                s.Box(Finish.Iron,x-.266f,1.03f,1.507f,.037f,.128f,.025f);
                for(int k=0;k<4;k++)s.Box(Finish.Iron,x,.27f+k*.047f,1.525f,.41f,.015f,.017f);
            }
            s.Box(Finish.Grille,1.73f,1.03f,1.815f,1.01f,1.67f,.84f,.019f);
            s.Box(Finish.Galvanized,1.73f,1.93f,1.85f,.47f,.19f,.49f,.014f);
            s.Box(Finish.Iron,.06f,2.39f,2.11f,4.88f,.12f,.145f,.009f);
            for(int i=0;i<3;i++)
            {
                float x=-1.94f+i*.11f;
                s.Pipe(Finish.Cable,.029f,7,P(x,2.028f,2.01f),P(x,2.23f,2.01f),
                    P(x,2.34f,2.055f),P(x+.12f,2.38f,2.06f));
            }
            // Solid vestibule return, on the other side of the lower stair landing.
            s.Box(Finish.Paving,0,.03f,-1.95f,2.46f,.12f,.52f,.009f);
            s.Box(Finish.Iron,0,1.47f,-2.24f,1.65f,2.40f,.035f,.012f);
        }

        private static void ServicePaving(Shape s)
        {
            const float top=.014f;
            foreach(int side in new[]{-1,1})
            {
                for(int i=0;i<4;i++)
                    s.Box(Finish.Paving,side*3.18f,top,-1.855f+i*1.237f,.56f,.062f,1.230f,.014f);
                s.Box(Finish.Paving,side*2.30f,top,-2.715f,1.97f,.062f,.48f,.011f);
            }
            for(int i=0;i<5;i++)
                s.Box(Finish.Paving,-2.77f+i*1.384f,top,2.762f,1.378f,.062f,.625f,.014f);
        }

        private static void PitchedPan(Shape s,Finish finish,float l,float r,float front,float back,float frontTop,float backTop,float thickness)
        {
            var a=P(l,frontTop,front);var b=P(l,backTop,back);var c=P(r,backTop,back);var d=P(r,frontTop,front);
            var t=P(0,-thickness,0);
            s.Quad(finish,a,b,c,d);s.Quad(finish,d+t,c+t,b+t,a+t);
            s.Quad(finish,b+t,b,a,a+t);s.Quad(finish,d+t,d,c,c+t);
            s.Quad(finish,a+t,a,d,d+t);s.Quad(finish,c+t,c,b,b+t);
        }

        private static void LiftingEye(Shape s,float x,float y,float z)
        {
            s.Pipe(Finish.Rust,.018f,8,P(x-.063f,y,z),P(x-.063f,y+.053f,z),
                P(x-.040f,y+.091f,z),P(x,y+.105f,z),P(x+.040f,y+.091f,z),P(x+.063f,y+.053f,z),P(x+.063f,y,z));
        }

        private static void ServiceRoof(Shape s)
        {
            // Roof anchor y=2.90. One contiguous soffit closes both compartments above the walls.
            s.Box(Finish.Shadow,0,-.049f,0,6.02f,.16f,5.05f,.014f);
            const float split=-.94f;
            float left=-2.98f,right=2.98f;
            s.Box(Finish.Concrete,(left+split)/2,.044f,0,split-left,.24f,5.04f,.024f);
            s.Box(Finish.Paving,(left+split)/2,.169f,0,split-left-.054f,.026f,4.996f,.006f);
            for(int i=0;i<7;i++)
            {
                float l=Mathf.Lerp(split,right,i/7f),r=Mathf.Lerp(split,right,(i+1)/7f);
                PitchedPan(s,Finish.Enamel,l,r,-2.48f,2.48f,.104f,.039f,.058f);
                if(i!=0)PitchedPan(s,Finish.Iron,l-.017f,l+.017f,-2.48f,2.48f,.146f,.082f,.047f);
            }
            s.Box(Finish.Rust,split,.156f,0,.089f,.111f,5.07f,.012f);
            foreach(int side in new[]{-1,1})
            {
                s.Box(Finish.Concrete,right+.002f,.073f,side*1.25f,.114f,.22f,2.50f,.012f);
                s.Box(Finish.Concrete,(split+right)/2,.067f,side*2.492f,right-split,.215f,.12f,.012f);
            }
            foreach(float z in new[]{-1.41f,1.15f})LiftingEye(s,-1.405f,.184f,z);
            // Panel feeds turn away from the rear wall, in gentle sweeps into a bolted weatherhead.
            for(int i=0;i<4;i++)
            {
                float x=-2.427f+i*.098f,delta=i*.014f;
                s.Pipe(Finish.Cable,.035f,8,P(x,-.213f,2.593f),P(x,.025f,2.593f),P(x,.119f,2.566f),
                    P(x,.195f,2.496f),P(x,.224f,2.388f),P(x,.225f,2.22f),P(x+.06f,.225f,2.12f),
                    P(x+.33f+delta,.225f,1.91f+delta),P(x+.40f+delta,.225f,1.82f+delta));
            }
            s.Box(Finish.Iron,-1.849f,.218f,1.82f,.55f,.132f,.134f,.009f);
            s.Box(Finish.Rust,-2.28f,.239f,2.28f,.40f,.068f,.055f,.007f);
        }

        private static void ThroatRoof(Shape s)
        {
            // Local z -1.12..2.44 covers door-relative z=1.13..4.69, under both flashing laps.
            s.Box(Finish.Concrete,0,.033f,.66f,2.79f,.23f,3.56f,.022f);
            s.Box(Finish.Paving,0,.150f,.66f,2.747f,.025f,3.51f,.006f);
            s.Box(Finish.Rust,0,.187f,2.30f,2.84f,.061f,.142f,.009f);
            foreach(float x in new[]{-1.368f,1.368f})
                s.Box(Finish.Concrete,x,.158f,.615f,.052f,.041f,3.34f,.006f);
            foreach(float x in new[]{-.89f,.89f})LiftingEye(s,x,.166f,.79f);
        }
    }
}
