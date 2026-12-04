import json,glob,statistics as st,math,csv,sys
DIV=176.8
names={}
for f in glob.glob('*.json'):
    for it in json.load(open(f)).get('items',[]): names[it['id']]=it['name']
out=[]
for p in glob.glob('det/*.json'):
    t,i=p[4:-5].split('__',1)
    try: d=json.load(open(p))
    except: continue
    pr={x['id']:x for x in d.get('pairs',[])}
    if 'chaos' not in pr: continue
    c=pr['chaos']; price=c.get('rate') or 0
    h=sorted(c['history'],key=lambda x:x['timestamp'])[-8:]
    rates=[x['rate'] for x in h if x.get('rate')]
    if len(rates)<5 or price<=0: continue
    ch=[abs(rates[k]/rates[k-1]-1) for k in range(1,len(rates))]
    vol7=st.mean(ch)*100
    trend=(rates[-1]/rates[0]-1)*100
    vday=sum(x['volumePrimaryValue'] for x in pr.values())
    cvol=c['volumePrimaryValue']
    dv=pr.get('divine'); div_c=None; divg=None; dvol=0
    if dv and dv.get('rate'):
        div_c=dv['rate']*DIV; dvol=dv['volumePrimaryValue']; divg=(price/div_c-1)*100
    name=names.get(i,i)
    out.append(dict(type=t,name=name,price=round(price,2),vol_day=vday,chaos_vol=cvol,div_vol=dvol,
        swing7=round(vol7,1),trend7=round(trend,1),div_implied=round(div_c,2) if div_c else '',divgap=round(divg,1) if divg is not None else ''))
# flip score: swing * sqrt(volume), require price>=3, avoid crashing
for r in out:
    pen=1.0 if r['trend7']>-25 else 0.4
    r['score']=round(r['swing7']*math.sqrt(r['vol_day'])/100*pen,1) if r['price']>=3 else 0
out.sort(key=lambda r:-r['score'])
with open('../candidates.csv','w',newline='') as f:
    w=csv.DictWriter(f,fieldnames=list(out[0].keys()));w.writeheader();w.writerows(out)
print(f"{'type':14}{'name':38}{'price':>8}{'vol/day':>9}{'swing%':>7}{'trend%':>7}{'divgap%':>8}{'divvol':>7}{'score':>7}")
for r in out[:30]:
    print(f"{r['type']:14}{r['name'][:37]:38}{r['price']:>8}{r['vol_day']:>9}{r['swing7']:>7}{r['trend7']:>7}{str(r['divgap']):>8}{r['div_vol']:>7}{r['score']:>7}")
print('\n-- biggest chaos/div gaps with both sides liquid (div_vol>=1000, price>=20c)')
g=[r for r in out if r['divgap']!='' and r['div_vol']>=1000 and r['chaos_vol']>=1000 and r['price']>=20]
g.sort(key=lambda r:-abs(r['divgap']))
for r in g[:15]:
    print(f"{r['type']:14}{r['name'][:37]:38}{r['price']:>8} div-implied {r['div_implied']:>8} gap {r['divgap']:>6}% vols {r['chaos_vol']}/{r['div_vol']}")
