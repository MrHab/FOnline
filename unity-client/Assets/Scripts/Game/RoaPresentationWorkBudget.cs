using System;

namespace RealmOfAshes.Game
{
    /// <summary>Fair bounded traversal. Work skipped by its cadence does not consume the budget.</summary>
    public struct RoaPresentationWorkBudget
    {
        int cursor, count, visited, remaining;
        public void Begin(int count, int capacity)
        {
            this.count=Math.Max(0,count);visited=0;remaining=Math.Max(0,capacity);
            cursor=this.count>0?cursor%this.count:0;
        }
        public bool Next(out int index)
        {
            index=0;
            if(visited>=count||remaining<=0)return false;
            index=cursor;cursor=(cursor+1)%count;visited++;return true;
        }
        public void Applied() { if(remaining>0)remaining--; }
    }
}
