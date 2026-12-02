using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Contacts from a presentation-only local physics scene.</summary>
    public sealed class RoaRagdollContact : MonoBehaviour
    {
        public int StaticContacts { get; private set; }
        public int StaticSupportContacts { get; private set; }
        public int DynamicSupportContacts { get; private set; }
        public string DynamicSupportBody { get; private set; }
        public void BeginStep() { StaticContacts = 0;StaticSupportContacts=0;DynamicSupportContacts=0;DynamicSupportBody=null; }
        void OnCollisionEnter(Collision collision) => Count(collision);
        void OnCollisionStay(Collision collision) => Count(collision);
        void Count(Collision collision)
        {
            if (collision.rigidbody != null)
            {
                for(int i=0;i<collision.contactCount;i++)if(collision.GetContact(i).normal.y>.2f)
                {DynamicSupportContacts++;DynamicSupportBody=collision.rigidbody.name;}
                return;
            }
            StaticContacts += collision.contactCount;
            for(int i=0;i<collision.contactCount;i++)if(collision.GetContact(i).normal.y>.2f)StaticSupportContacts++;
        }
    }
}
