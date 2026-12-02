"""Export a portable per-artifact art pack. Output is explicitly supplied by the caller."""
import argparse
import json
from pathlib import Path
import shutil
import zipfile

ROOT=Path(__file__).resolve().parents[1]

def main():
    parser=argparse.ArgumentParser();parser.add_argument('--output',type=Path,required=True)
    args=parser.parse_args();destination=args.output.resolve();destination.mkdir(parents=True,exist_ok=True)
    catalog=json.loads((ROOT/'docs/art/artifacts/catalog.json').read_text(encoding='utf-8'))
    definitions=json.loads((ROOT/'data/artifacts.json').read_text(encoding='utf-8'))
    anomalies=json.loads((ROOT/'data/anomalies.json').read_text(encoding='utf-8'))
    html=(ROOT/'docs/art/artifacts/index.html').read_text(encoding='utf-8')
    rows=[]
    for row in catalog['artifacts']:
        folder=destination/row['id'];folder.mkdir(parents=True,exist_ok=True)
        for field,name in [('reference','reference.png'),('modelReference','model-reference.png'),('icon','icon.png'),('model','model.glb'),('blend','source.blend')]:
            shutil.copy2(ROOT/row[field],folder/name)
            relative=Path(__import__('os').path.relpath(ROOT/row[field],ROOT/'docs/art/artifacts')).as_posix()
            html=html.replace(relative,row['id']+'/'+name)
        for view in row['views']:shutil.copy2(ROOT/view,folder/Path(view).name)
        shutil.copy2(ROOT/row['sourceModel'],folder/'rodin-original.glb')
        shutil.copy2(ROOT/row['rodinInput'],folder/'rodin-input.png')
        shutil.copy2(ROOT/'source-assets/artifacts-rodin'/(row['id']+'.json'),folder/'rodin-generation.json')
        shutil.copy2(ROOT/Path(row['reference']).parent/'hero.png',folder/'hero.png')
        type_row=next(x for x in definitions['types'] if x['id']==row['id'])
        names=[next(x['displayName'] for x in anomalies['types'] if x['id']==a) for a in row['anomalyIds']]
        text='\n'.join([row['displayName'],row['description'],'','Источник: '+', '.join(names),
            'Пассивный эффект (база Т2): '+type_row['benefit'],'Цена эффекта: '+type_row['cost'],
            'Активное умение: '+row['activeAbility']['name'],'КД: '+str(row['activeAbility']['cooldownSeconds'])+' с',
            'Тиры: Т1–Т5; сила зависит от свойств экземпляра.','',row['visualBrief'],
            'Новая модель создана Hyper3D Rodin Gen-2.5 по оригинальному референсу imagegen.',
            'Rodin: '+row['rodinResultUrl'],
            'Исходный Rodin GLB: rodin-original.glb; физический размер игрового model.glb задан с разрешения автора.',
            'Редактируемый источник: source.blend. Игровая модель: model.glb.',
            'Промпт референса: '+row['conceptPrompt'],''])
        (folder/'description.txt').write_text(text,encoding='utf-8')
        rows.append({**row,'reference':row['id']+'/reference.png','modelReference':row['id']+'/model-reference.png',
            'icon':row['id']+'/icon.png','model':row['id']+'/model.glb','blend':row['id']+'/source.blend',
            'views':[row['id']+'/'+Path(v).name for v in row['views']]})
    (destination/'index.html').write_text(html,encoding='utf-8')
    (destination/'catalog.json').write_text(json.dumps({**catalog,'artifacts':rows},ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
    shutil.copy2(ROOT/'docs/art/artifacts/overview.png',destination/'overview.png')
    shutil.copy2(ROOT/'source-assets/artifacts-v2/reference-prompts.json',destination/'reference-prompts.json')
    archive=destination.with_suffix('.zip')
    with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED,compresslevel=6) as output:
        for file in sorted(destination.rglob('*')):
            if file.is_file():output.write(file,file.relative_to(destination).as_posix())
    print(str(archive)+' | '+str(len(rows))+' original artifact sets | '+str(archive.stat().st_size)+' bytes')

if __name__=='__main__':main()
