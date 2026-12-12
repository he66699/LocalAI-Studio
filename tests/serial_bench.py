"""Run from LocalAI with Basalt/.venv/Scripts/python.exe -B."""
import sys,json,time,threading,hashlib
from pathlib import Path
root=Path.cwd()
sys.path.insert(0,str(root/'Manager'))
import service, hardware, psutil
import long_context_iq as iq
base='http://127.0.0.1:18080'
data=root/'Manager'/'.build'/('serial-'+str(int(time.time())))
data.mkdir()
(data/'settings.json').write_text(json.dumps({'rules':{'ram':{'mode':'高','limit':92}}}))
rt=service.Runtime(data)
budget=int(sys.argv[1]) if len(sys.argv)>1 else 13
out=Path(__file__).resolve().parent.parent/'results'/('bench.json' if budget==13 else f'bench-{budget}gib.json')
facts=['Vault label: CEDAR.','Relay identifier: R7.','Southern terminal: LIMA.','Authorized seal: JADE.','Map CEDAR to locker 19.','Map R7 to district EAST.','The LIMA contact is UMA.','Revision 1: quota 17; color BLUE.','Revision 3: quota 31. Revision 2: color GOLD.','No owner name is recorded.']
questions=['Vault label?','Relay identifier?','Southern terminal?','Authorized seal?','Which locker serves the vault label?','Which district serves the relay?','Who is the southern terminal contact?','Latest quota?','Latest color?','Owner name? Reply UNKNOWN if absent.']
keys=['Q'+str(i+1) for i in range(10)]
answers=['CEDAR','R7','LIMA','JADE','19','EAST','UMA','31','GOLD','UNKNOWN']
def prompt(n):
    return ('\n'+iq.FILLER*n+'\n').join(facts)+'\nReturn a JSON object with short string answers.\n'+'\n'.join(k+': '+q for k,q in zip(keys,questions))
results=[]
long=None
for file in ['qwen4-13g-direct.json','qwen4-13g-direct-abliterated.json']:
    row={'config':file,'tests':[]}
    results.append(row)
    try:
        cfg=service.read_json(root/'Basalt'/'configs'/file)
        cfg['models'][0]['max-context']=64000
        cfg['engine']['max-running']=1
        cfg['engine']['resident-budget-gib']=budget
        t=time.monotonic()
        rt.run_engine(file,cfg)
        row.update(load_s=round(time.monotonic()-t,2),model=rt.model)
        if long is None:
            n=250
            for _ in range(5):
                long=prompt(n)
                tokens=iq.token_count(base,long,15)
                if 58000<=tokens<=60000:break
                n=max(1,round(n*59000/tokens))
            assert 58000<=tokens<=60000
        for label,text in [('short',prompt(0)),('long',long)]:
            count=iq.token_count(base,text,15)
            context=service.json_request(18080,'/v1/status')['context']
            ceiling=context.get('elastic_kv_ceiling')
            if isinstance(ceiling,(int,float)) and ceiling<count+600:raise RuntimeError('insufficient KV capacity')
            if psutil.virtual_memory().available<4*2**30:raise RuntimeError('RAM guard')
            finished=threading.Event()
            measurements=[]
            def watch():
                while not finished.is_set():
                    free=psutil.virtual_memory().available/2**30
                    measurements.append((free,hardware.gpu().get('used',0)/2**20))
                    if free<4:
                        row['guard_min_free_gib']=free
                        rt.stop_engine(False)
                        return
                    finished.wait(.5)
            monitor=threading.Thread(target=watch);monitor.start()
            start=time.monotonic()
            try:
                schema={'type':'object','properties':{k:{'type':'string'} for k in keys},'required':keys,'additionalProperties':False}
                response=iq.request_json(base+'/v1/chat/completions',{'model':rt.model,'messages':[{'role':'user','content':text}],'temperature':0,'max_tokens':512,'enable_thinking':False,'response_format':{'type':'json_schema','json_schema':{'name':'quiz','strict':True,'schema':schema}}},180)
                actual=json.loads(response['choices'][0]['message']['content'])
                marks={k:str(actual.get(k,'')).strip().upper()==a for k,a in zip(keys,answers)}
                row['tests'].append(dict(label=label,score=sum(marks.values()),marks=marks,answers=actual,usage=response['usage'],timings=response.get('timings'),seconds=round(time.monotonic()-start,2),min_free_gib=min(v[0] for v in measurements),max_gpu_mib=max(v[1] for v in measurements),sha256=hashlib.sha256(text.encode()).hexdigest()))
                print(rt.model,label,row['tests'][-1]['score'],flush=True)
            finally:
                finished.set();monitor.join()
    except Exception as e:row['error']=str(e)[:350];print(row['error'],flush=True)
    finally:
        rt.stop_engine()
        out.write_text(json.dumps(results,indent=2))
    for _ in range(30):
        if not service.port_open(18080) and not any(p.info['name']=='basalt.exe' for p in psutil.process_iter(['name'])) and hardware.gpu().get('used',0)<4*2**30:break
        time.sleep(1)
    else:break
