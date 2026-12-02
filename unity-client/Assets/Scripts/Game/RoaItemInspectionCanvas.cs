using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace RealmOfAshes.Game
{
    /// <summary>Read-only item card. The camera frames the authored model without scaling it.</summary>
    public sealed class RoaItemInspectionCanvas : MonoBehaviour
    {
        public static RoaItemInspectionCanvas Instance { get; private set; }
        public static bool IsOpen => Instance != null && Instance._canvas != null && Instance._canvas.gameObject.activeSelf;
        public string ItemId { get; private set; }
        public bool ModelReady => _model != null;
        public Quaternion ModelRotation => _pivot != null ? _pivot.localRotation : Quaternion.identity;
        Canvas _canvas;Transform _scene,_pivot;Camera _camera;RenderTexture _texture;GameObject _model;Renderer[] _renderers;
        RawImage _image;Text _name,_description,_stats,_status;int _request;float _yaw=-25,_pitch=12,_zoom=1,_radius=1;
        public static RoaItemInspectionCanvas Show(GameObject host,string id,JObject lot=null)
        {
            if(Instance==null)Instance=host.GetComponent<RoaItemInspectionCanvas>()??host.AddComponent<RoaItemInspectionCanvas>();
            Instance.Open(id,lot);return Instance;
        }
        void Open(string id,JObject lot)
        {
            Build();RoaItemPopups.Instance?.Hide();ItemId=RoaInventory.BaseId(id);_canvas.gameObject.SetActive(true);_scene.gameObject.SetActive(true);
            _name.text=RoaItemData.Name(id);var info=RoaItemInfo.Get(id);
            _description.text=RoaItemData.Description(id);if(string.IsNullOrEmpty(_description.text))_description.text=info?.Desc??string.Empty;
            string characteristics=info?.Stat??string.Empty;
            _stats.text=(info?.Type??"Предмет")+"\n"+characteristics
                +(characteristics.Contains("Вес")?string.Empty:"\nВес: "+RoaItemData.Weight(id).ToString("0.###")+" кг")
                +"\nВ стопке: до "+RoaItemData.StackLimit(id)+"\nБазовая стоимость: "+RoaItemData.BasePrice(id)+" марок";
            if(lot?["price"]!=null)_stats.text+="\nЦена предложения: "+lot["price"]+" марок за шт.";
            if(lot?["condition"]!=null)_stats.text+="\nСостояние: "+lot["condition"]+"%";
            string artifact=RoaAuctionCanvas.AuctionArtifactLine(lot);if(!string.IsNullOrWhiteSpace(artifact))_stats.text+="\n"+artifact.Trim();
            _yaw=-25;_pitch=12;_zoom=1;_status.text="Загрузка модели…";
            int request=++_request;ClearModel();_ = Load(id,request);
        }
        public void Close()
        {
            ++_request;ClearModel();if(_canvas!=null)_canvas.gameObject.SetActive(false);if(_scene!=null)_scene.gameObject.SetActive(false);
        }
        async Task Load(string id,int request)
        {
            GameObject model=null;var staging=new GameObject("Pending item inspection");staging.SetActive(false);staging.transform.SetParent(_pivot,false);
            try
            {
                model=await RoaGroundItems.InstantiateInspectionModel(RoaGameBootstrap.ActiveBaseUrl,id,staging.transform);
                if(this==null||request!=_request||!IsOpen){if(model!=null)Destroy(model);return;}
                if(model==null)throw new InvalidOperationException("Модель недоступна.");
                model.transform.SetParent(_pivot,false);model.SetActive(true);
                var renderers=model.GetComponentsInChildren<Renderer>(true).Where(r=>r.enabled&&r.gameObject.activeInHierarchy).ToArray();
                if(renderers.Length==0)throw new InvalidOperationException("В модели нет видимой геометрии.");
                foreach(var collider in model.GetComponentsInChildren<Collider>(true))collider.enabled=false;
                foreach(var rigidbody in model.GetComponentsInChildren<Rigidbody>(true))rigidbody.isKinematic=true;
                foreach(var light in model.GetComponentsInChildren<Light>(true))light.enabled=false;
                foreach(var renderer in renderers){renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=false;}
                foreach(var node in model.GetComponentsInChildren<Transform>(true))node.gameObject.layer=30;
                var bounds=renderers[0].bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);
                model.transform.position+=_pivot.position-bounds.center;_radius=Mathf.Max(.02f,bounds.extents.magnitude);
                _camera.nearClipPlane=Mathf.Max(.001f,_radius*.005f);_camera.farClipPlane=Mathf.Max(10,_radius*10);
                _camera.transform.localPosition=new Vector3(0,0,-_radius*4);_camera.transform.localRotation=Quaternion.identity;
                _model=model;_renderers=renderers;_status.text="Потяните модель, чтобы повернуть · колесо — масштаб";Rotate(Vector2.zero);
            }
            catch(Exception error)
            {
                if(model!=null&&model!=_model)Destroy(model);
                if(this!=null&&request==_request)_status.text="Не удалось загрузить модель. Закройте карточку и попробуйте снова.";
                Debug.LogWarning("[ROA] Item inspection "+id+": "+error.Message);
            }
            finally{if(staging!=null)Destroy(staging);}
        }
        public void Rotate(Vector2 delta)
        {
            _yaw+=delta.x*.45f;_pitch=Mathf.Clamp(_pitch-delta.y*.45f,-75,75);if(_pivot!=null)_pivot.localRotation=Quaternion.Euler(_pitch,_yaw,0);
        }
        public void Zoom(float delta){_zoom=Mathf.Clamp(_zoom-delta*.1f,.5f,1.8f);}
        void Update(){if(IsOpen&&Input.GetKeyDown(KeyCode.Escape))Close();}
        void LateUpdate()
        {
            if(!IsOpen||!ModelReady)return;_camera.aspect=Mathf.Max(.1f,_image.rectTransform.rect.width/Mathf.Max(1,_image.rectTransform.rect.height));
            var bounds=_renderers[0].bounds;foreach(var renderer in _renderers.Skip(1))bounds.Encapsulate(renderer.bounds);
            _camera.orthographicSize=Mathf.Max(.005f,Mathf.Max(bounds.extents.y,bounds.extents.x/_camera.aspect)*1.12f*_zoom);
            var centre=_scene.InverseTransformPoint(bounds.center);_camera.transform.localPosition=new Vector3(centre.x,centre.y,-_radius*4);
            if(GraphicsSettings.currentRenderPipeline!=null)RenderPipeline.SubmitRenderRequest(_camera,new RenderPipeline.StandardRequest{destination=_texture});else _camera.Render();
            _image.enabled=true;
        }
        void ClearModel(){if(_image!=null)_image.enabled=false;if(_model!=null){_model.SetActive(false);Destroy(_model);_model=null;}if(_pivot!=null)_pivot.localRotation=Quaternion.identity;}
        void OnDestroy(){++_request;if(Instance==this)Instance=null;if(_scene!=null)Destroy(_scene.gameObject);if(_texture!=null){_texture.Release();Destroy(_texture);}}
        static RectTransform Rect(string name,Transform parent,Vector2 min,Vector2 max,Vector2 from,Vector2 to)
        {
            var r=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();r.SetParent(parent,false);r.anchorMin=min;r.anchorMax=max;r.offsetMin=from;r.offsetMax=to;return r;
        }
        static Text Label(string name,Transform parent,int size)
        {
            var r=Rect(name,parent,Vector2.zero,Vector2.one,Vector2.zero,Vector2.zero);var t=r.gameObject.AddComponent<Text>();t.font=RoaUiFont.Default;t.fontSize=size;t.color=new Color(.94f,.87f,.68f);t.raycastTarget=false;t.horizontalOverflow=HorizontalWrapMode.Wrap;t.verticalOverflow=VerticalWrapMode.Truncate;return t;
        }
        void Build()
        {
            if(_canvas!=null)return;
            var go=new GameObject("ItemInspectionCanvas",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler),typeof(GraphicRaycaster));go.transform.SetParent(transform,false);
            _canvas=go.GetComponent<Canvas>();_canvas.renderMode=RenderMode.ScreenSpaceOverlay;_canvas.sortingOrder=90;RoaUiScale.Apply(go.GetComponent<CanvasScaler>());
            var dim=Rect("Backdrop",go.transform,Vector2.zero,Vector2.one,Vector2.zero,Vector2.zero);dim.gameObject.AddComponent<Image>().color=new Color(0,0,0,.75f);dim.gameObject.AddComponent<Button>().onClick.AddListener(Close);
            var panel=Rect("ItemCard",go.transform,new Vector2(.08f,.1f),new Vector2(.92f,.9f),Vector2.zero,Vector2.zero);panel.gameObject.AddComponent<Image>().color=new Color(.075f,.071f,.055f,.99f);
            _name=Label("ItemName",panel,25);_name.rectTransform.anchorMin=new Vector2(0,1);_name.rectTransform.offsetMin=new Vector2(24,-66);_name.rectTransform.offsetMax=new Vector2(-70,-16);
            var close=Rect("Close",panel,Vector2.one,Vector2.one,new Vector2(-62,-58),new Vector2(-12,-12));close.gameObject.AddComponent<Image>().color=new Color(.3f,.2f,.13f);close.gameObject.AddComponent<Button>().onClick.AddListener(Close);Label("Text",close,27).text="×";
            var view=Rect("ModelViewport",panel,new Vector2(0,0),new Vector2(.49f,1),new Vector2(20,58),new Vector2(-8,-70));_image=view.gameObject.AddComponent<RawImage>();_image.color=Color.white;view.gameObject.AddComponent<DragView>().Owner=this;
            var right=Rect("DescriptionScroll",panel,new Vector2(.5f,0),Vector2.one,new Vector2(10,58),new Vector2(-20,-72));right.gameObject.AddComponent<Image>().color=new Color(0,0,0,.08f);right.gameObject.AddComponent<RectMask2D>();
            var content=Rect("Content",right,Vector2.up,Vector2.one,Vector2.zero,Vector2.zero);content.pivot=Vector2.up;
            var layout=content.gameObject.AddComponent<VerticalLayoutGroup>();layout.childControlHeight=true;layout.childControlWidth=true;layout.childForceExpandHeight=false;layout.spacing=18;layout.padding=new RectOffset(12,12,12,16);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit=ContentSizeFitter.FitMode.PreferredSize;
            _description=Label("Description",content,19);_description.gameObject.AddComponent<ContentSizeFitter>().verticalFit=ContentSizeFitter.FitMode.PreferredSize;
            _stats=Label("Characteristics",content,18);_stats.gameObject.AddComponent<ContentSizeFitter>().verticalFit=ContentSizeFitter.FitMode.PreferredSize;
            var scroll=right.gameObject.AddComponent<ScrollRect>();scroll.viewport=right;scroll.content=content;scroll.horizontal=false;scroll.movementType=ScrollRect.MovementType.Clamped;
            _status=Label("PreviewStatus",panel,14);_status.rectTransform.anchorMax=new Vector2(1,0);_status.rectTransform.offsetMin=new Vector2(24,12);_status.rectTransform.offsetMax=new Vector2(-24,48);
            _scene=new GameObject("ItemInspectionStudio").transform;_scene.SetParent(transform,false);_scene.position=new Vector3(0,-20000,0);_scene.gameObject.layer=30;
            _pivot=new GameObject("ItemPivot").transform;_pivot.SetParent(_scene,false);
            _camera=new GameObject("ItemCamera",typeof(Camera)).GetComponent<Camera>();_camera.transform.SetParent(_scene,false);_camera.enabled=false;_camera.orthographic=true;_camera.cullingMask=1<<30;_camera.clearFlags=CameraClearFlags.SolidColor;_camera.backgroundColor=new Color(.035f,.04f,.04f,1);_camera.allowHDR=false;
            _texture=new RenderTexture(640,640,24,RenderTextureFormat.ARGB32){name="ItemInspectionPreview"};_texture.Create();_camera.targetTexture=_texture;_image.texture=_texture;
            foreach(var pair in new[]{(new Vector3(40,-35,0),1.5f),(new Vector3(15,130,0),.8f)}){var l=new GameObject("ItemLight",typeof(Light)).GetComponent<Light>();l.transform.SetParent(_scene,false);l.transform.localRotation=Quaternion.Euler(pair.Item1);l.type=LightType.Directional;l.intensity=pair.Item2;l.shadows=LightShadows.None;l.cullingMask=1<<30;}
        }
        sealed class DragView:MonoBehaviour,IDragHandler,IScrollHandler
        {
            public RoaItemInspectionCanvas Owner;
            public void OnDrag(PointerEventData e){Owner.Rotate(e.delta);}
            public void OnScroll(PointerEventData e){Owner.Zoom(e.scrollDelta.y);}
        }
    }
}



