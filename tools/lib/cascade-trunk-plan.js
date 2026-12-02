'use strict';
const assert=require('node:assert/strict'),crypto=require('node:crypto');
const digest=value=>crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
function apply(catalog,plan){
  assert.equal(plan.schema,'roa.cascadeTrunkBurialPlan.v1');
  for(const row of plan.rows){
    const p=catalog.profiles.find(p=>p.zoneId===row.zoneId);assert(p,'Missing Cascade owner '+row.zoneId);
    const index=p.processPipes.findIndex(r=>r.id===row.id);assert(index>=0,'Missing Cascade trunk '+row.id);
    const current=digest(p.processPipes[index]);if(current===row.resultSHA256)continue;
    assert.equal(current,row.sourceSHA256,'Cascade trunk source changed; remeasure actual saved ground '+row.id);
    assert.equal(digest(row.result),row.resultSHA256);assert.equal(row.result.id,row.id);
    assert.equal(row.result.halfWidth,p.processPipes[index].halfWidth,'Preserve pipe diameter');
    p.processPipes[index]=structuredClone(row.result);
  }
}
module.exports={apply,digest};
