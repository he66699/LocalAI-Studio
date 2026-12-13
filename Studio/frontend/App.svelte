<script>
 import {onMount,tick} from 'svelte'
 import ModelSettings from './ModelSettings.svelte'
 let savingModel=false
 import Sidebar from './upstream/Sidebar.svelte'
 import Pencil from './upstream/PencilSquare.svelte'
 import Send from './upstream/ArrowUpCircle.svelte'
 import Textarea from './upstream/Textarea.svelte'
 import logo from './upstream/favicon.png'
 import {convertMessagesToHistory,createMessagesList} from './upstream/history'
 const titles={models:'本地模型',channels:'上游渠道',groups:'API 分组',keys:'客户端密钥',lan:'局域网关',logs:'请求日志'}
 let lanBusy=false
 $: lanBase=state.lan?.enabled?'http://'+state.lan.address+':'+state.lan.port+'/v1':''
 $: lanBase6=state.lan?.enabled6?'http://['+state.lan.address6+']:'+state.lan.port6+'/v1':''
 function lanDraft(){
   if(!state.lan)return
   draft=structuredClone(state.lan)
   if(!draft.enabled&&!draft.addresses.includes(draft.address))draft.address=draft.addresses[0]||''
   if(!draft.enabled6&&!draft.addresses6.includes(draft.address6))draft.address6=draft.addresses6[0]||''
 }
 async function applyLan(){
   lanBusy=true
   await run(async()=>{
     state.lan=await api('lan',draft)
     dirty=false
     lanDraft()
     notice=(state.lan.enabled||state.lan.enabled6)?'网关已开启，设置已保存':'网关已关闭'
   })
   lanBusy=false
 }
 const modes={before:'服务端在前',after:'客户端在前',replace:'仅用服务端指令',off:'关闭注入'}
 const filters={group_name:'分组',key_name:'密钥名称',channel_name:'渠道',model:'模型',status:'状态码',min_ms:'最短耗时 ms',max_ms:'最长耗时 ms'}
 const base=location.origin+'/v1'
 let page='chat', state={keys:[],channels:[],groups:[],models:[]}, draft={}, dirty=false, error='', notice='', show=false
 let sample='请介绍一下你自己', instruction='', preview=[], logs=[], query={}, selectedKey='', model='', message='', busy=false, controller
 let side=localStorage.side||'left', width=Number(localStorage.width)||246, visible=true, drag
 let chats=JSON.parse(localStorage.chats||'[]'), current=null, messages=[], thread
 $: group=state.groups.find(g=>g.id===state.keys.find(k=>k.id===selectedKey)?.group_id)
 $: channel=state.channels.find(c=>c.id===draft.channel)
 $: choices=group?.models||[]
 $: if(!choices.includes(model)) model=choices[0]||''
 async function api(path,data){
   const res=await fetch('/studio/'+path,{method:data?'POST':'GET',headers:{'X-Studio-Session':window.studioToken||'','Content-Type':'application/json'},body:JSON.stringify(data)})
   const json=await res.json()
   if(!res.ok) throw Error(json.error.message)
   return json
 }
 async function run(action){
   error='';notice=''
   try{await action()}catch(e){if(e.name!=='AbortError')error=e.message}
 }
 async function refresh(){
   state=await api('state')
   if(page==='lan'&&!dirty)lanDraft()
   if(!state.keys.some(k=>k.id===selectedKey&&k.enabled))selectedKey=state.keys.find(k=>k.enabled)?.id||''
   if(page==='models'&&!dirty)draft=structuredClone(state.models.find(m=>m.name===draft.name)||state.models[0]||{})
 }
 function discard(){return !savingModel&&(!dirty||confirm('有未保存的修改，放弃这些修改？'))}
 function edit(row){
   if(!discard())return
   draft=row?structuredClone(row):{name:'',url:'http://127.0.0.1:18080/v1',enabled:true,models:[],channel:state.channels[0]?.id,group_id:state.groups[0]?.id,prompt:'',mode:'before'}
   dirty=false;show=false;preview=[];error='';notice=''
 }
 function go(next,chat=null){
   if(!discard()||busy||lanBusy)return
   dirty=false;page=next;edit(state[next]?.[0])
   if(next==='lan')lanDraft()
   if(next==='logs')loadLogs()
   if(next==='chat'){
     current=chat;messages=chat?createMessagesList(chat.history,chat.history.currentId):[];message=''
     if(chat){selectedKey=chat.key;model=chat.model}
   }
 }
 function save(){
   run(async()=>{
     const target=page
     const record=draft
     const payload={...record}
     if(target==='keys'&&!record.id&&!payload.secret)delete payload.secret
     const {id}=await api(target,payload)
     if(target!==page||record!==draft)return
     await refresh();dirty=false;edit(state[page].find(x=>x.id===id));notice='已保存'
   })
 }
 async function secret(table,row){
   if(row.secret!==undefined)return row.secret
   return (await api('reveal',{table,id:row.id})).secret
 }
 function renderPreview(){
   run(async()=>{
     let input=instruction?[{role:'system',content:instruction}]:[]
     input.push({role:'user',content:sample})
     preview=await api('preview',{messages:input,prompt:draft.prompt,mode:draft.mode})
   })
 }
 function loadLogs(){run(async()=>logs=await api('logs?'+new URLSearchParams(query)))}
 async function saveModel(){
   savingModel=true
   const name=draft.name
   try{
     await run(async()=>{
       const previous=state.models.find(m=>m.name===name).values
       const updated=await api('model-settings',{name,previous,values:draft.values})
       state.models=state.models.map(m=>m.name===name?updated:m)
       draft=structuredClone(updated)
       dirty=false
       notice='参数已保存，下次启动该模型时生效'
     })
   }finally{savingModel=false}
 }
 function launch(){
   const name=draft.name, action=draft.running?'stop':'start'
   if(!confirm((draft.running?'停止 ':'启动 ')+name+'？'))return
   run(async()=>{await api(action,{name});await refresh();edit(state.models.find(x=>x.name===name))})
 }
 function move(e){
   if(!drag)return
   if(drag==='resize')width=Math.max(188,Math.min(innerWidth*.43,side==='left'?e.clientX:innerWidth-e.clientX))
   else side=e.clientX>innerWidth/2?'right':'left'
 }
 function release(){if(drag){localStorage.side=side;localStorage.width=width;drag=null}}
 function persist(){
   current.history=convertMessagesToHistory(messages.map(({role,content})=>({role,content})))
   chats=[current,...chats.filter(c=>c.id!==current.id)]
   localStorage.chats=JSON.stringify(chats)
 }
 async function send(){
   if(busy||!message.trim()||!model||!selectedKey)return
   busy=true;controller=new AbortController()
   await run(async()=>{
     const token=await secret('keys',{id:selectedKey})
     if(!current)current={id:crypto.randomUUID(),title:message.slice(0,40)}
     current.model=model;current.key=selectedKey
     messages=[...messages,{role:'user',content:message}];message='';persist()
     const response=await fetch('/v1/chat/completions',{method:'POST',headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'},signal:controller.signal,
        body:JSON.stringify({model,stream:true,messages:messages.map(({role,content})=>({role,content}))})})
     if(!response.ok)throw Error('请求失败 '+response.status+'，请检查渠道与分组')
     messages=[...messages,{role:'assistant',content:''}]
     const reader=response.body.pipeThrough(new TextDecoderStream()).getReader()
     let buffer=''
     while(true){
       const {done,value}=await reader.read()
       buffer+=value||''
       let lines=buffer.split('\n');buffer=done?'':lines.pop()
       for(const line of lines){
         if(!line.startsWith('data:')||line.slice(5).trim()==='[DONE]')continue
         const part=JSON.parse(line.slice(5)).choices?.[0]?.delta?.content
         if(part)messages[messages.length-1].content+=part
       }
       await tick();if(thread)thread.scrollTop=thread.scrollHeight
       if(done)break
     }
   })
   busy=false;if(current)persist()
 }
 const desktop=window.chrome?.webview
 function pickModel(){
   if(desktop)desktop.postMessage('pick-model')
   else addModel(prompt('输入本机 .basalt 文件的完整路径'))
 }
 async function addModel(path){
   if(!path||page!=='models'||!discard())return
   savingModel=true
   try{
     await run(async()=>{
       const model=await api('model-path',{path})
       state.models=[...state.models,model]
       draft=structuredClone(model)
       dirty=false
       notice='已添加路径，沿用普通版参数。启动前请检查模型兼容性和运行参数。'
     })
   }finally{savingModel=false}
 }
 let maximized=false
 onMount(()=>{
   run(refresh)
   window.studioDirty=()=>dirty
   desktop?.addEventListener('message',e=>{
     if(e.data.startsWith('model-path:'))addModel(e.data.slice(11))
     else maximized=e.data==='maximized'
   })
   desktop?.postMessage('ready')
 })
</script>
<svelte:window on:pointermove={move} on:pointerup={release} on:blur={release}/>
<div class="app" class:right={side==='right'} class:desktop={!!desktop} class:dockedRight={visible&&side==='right'}>
 {#if desktop}
 <div class="caption">
   <button aria-label="最小化" title="最小化" on:click={()=>desktop.postMessage('minimize')}>&#xE921;</button>
   <button aria-label={maximized?'还原':'最大化'} title={maximized?'还原':'最大化'} on:click={()=>desktop.postMessage('maximize')}>{maximized?'\uE923':'\uE922'}</button>
   <button aria-label="关闭" title="关闭" on:click={()=>desktop.postMessage('close')}>&#xE8BB;</button>
 </div>
 {/if}
 {#if visible}
 <aside style:width={width+'px'}>
   <button class="brand" on:pointerdown={()=>drag='dock'} title="拖动到窗口左侧或右侧"><img src={logo} alt="">Open WebUI <span>⠿</span></button>
   <button class="new" on:click={()=>go('chat')}><Pencil className="icon"/>新建对话</button>
   <small>管理</small>
   {#each Object.entries(titles) as [id,title]}<button class:active={page===id} on:click={()=>go(id)}>{title}</button>{/each}
   <small>最近对话</small>
   <div class="recent">{#each chats as c}<button class:active={page==='chat'&&current?.id===c.id} on:click={()=>go('chat',c)}>{c.title}</button>{/each}</div>
   <footer>LocalAI Studio · 本机</footer>
 </aside>
 <button aria-label="拖动调宽" class="resize" on:pointerdown={()=>drag='resize'}></button>
 {/if}
 <main>
 <header><button aria-label="切换侧栏" on:click={()=>visible=!visible}><Sidebar className="icon"/></button>
 {#if page==='chat'}
  <label>模型<select bind:value={model} disabled={busy}>{#each choices as m}<option>{m}</option>{/each}</select></label>
  <label>使用密钥<select bind:value={selectedKey} disabled={busy}>{#each state.keys.filter(k=>k.enabled) as k}<option value={k.id}>{k.name}</option>{/each}</select></label>
  <span>{group?.name||'请选择可用的客户端密钥'}</span>
 {:else}<h2>{titles[page]}</h2>
   {#if page!=='lan'}<button class="end" on:click={()=>run(refresh)}>刷新</button>{/if}
 {/if}
 </header>
 {#if error}<div role="alert">{error}</div>{/if}
 {#if notice}<div class="notice">{notice}</div>{/if}
 {#if page==='chat'}
 <section class="thread" bind:this={thread}>
 {#if !messages.length}
 <div class="welcome"><img src={logo} alt=""><h1>今天想聊点什么？</h1>
 {#if !selectedKey}<p>首次使用，请先连接上游，再为每个分组创建客户端密钥。</p>
 <div class="row">{#each ['channels','groups','keys'] as id}<button on:click={()=>go(id)}>{titles[id]} →</button>{/each}</div>{/if}
 </div>
 {/if}
 {#each messages as m}<article class:user={m.role==='user'}>{m.content}</article>{/each}
 </section>
 <div class="compose">
 <div class="row">
 <Textarea bind:value={message} className="input" placeholder="给模型发送消息" maxSize={170} on:keydown={e=>{if(e.key==='Enter'&&!e.shiftKey&&!e.isComposing){e.preventDefault();send()}}}/>
 {#if busy}<button on:click={()=>controller.abort()}>停止</button>{:else}<button aria-label="发送" disabled={!model} on:click={send}><Send className="send"/></button>{/if}
 </div><small>Enter 发送，Shift + Enter 换行</small></div>
 {:else if page==='lan'}
 <section class="gateway">
 {#if state.lan}
 <form class="gateway-form" on:submit|preventDefault={applyLan} on:change={()=>dirty=true} on:input={()=>dirty=true}>
   <div class="gateway-heading">
     <div>
       <h3>监听设置 <span class="gateway-status" class:online={lanBase||lanBase6}>{lanBase||lanBase6?'运行中':'已关闭'}</span></h3>
       <small>通过 HTTP 提供模型列表和聊天接口。退出软件时停止监听，下次打开时恢复。</small>
     </div>
     <button type="button" disabled={lanBusy} on:click={()=>run(refresh)}>刷新网卡</button>
   </div>
   {#if state.lan.warning}<div role="alert">{state.lan.warning}</div>{/if}
   <div class="protocols">
     {#each ['','6'] as suffix}
       {@const version=suffix?'IPv6':'IPv4'}
       {@const addresses=suffix?state.lan.addresses6:state.lan.addresses}
       {@const endpoint=suffix?lanBase6:lanBase}
       <div class="protocol">
         <label class="protocol-heading">{version} 网关
           <input type="checkbox" role="switch" aria-label={'启用 '+version+' 网关'}
             bind:checked={draft['enabled'+suffix]} disabled={!draft['enabled'+suffix]&&!addresses.length}/>
         </label>
         <small>{suffix?'全球单播地址可能允许外网设备访问。':'选择与客户端位于同一局域网的网卡。'}</small>
         <label>网卡地址
           <select bind:value={draft['address'+suffix]} required={draft['enabled'+suffix]} disabled={!addresses.length}>
             {#each addresses as ip}<option value={ip}>{ip}</option>{:else}<option value="">暂无可用的 {version} 地址</option>{/each}
           </select>
           <small>{suffix?'支持唯一本地地址（ULA）和全球单播地址。':'网络切换后，点击“刷新网卡”更新地址列表。'}</small>
         </label>
         <label>监听端口
           <input type="number" required min="1024" max="65535" bind:value={draft['port'+suffix]}/>
           <small>{suffix?'可与 IPv4 共用端口，范围 1024–65535。':'默认 18089，可用范围 1024–65535。'}</small>
         </label>
         {#if endpoint}
           <div class="endpoint"><code>{endpoint}</code>
             <button type="button" on:click={()=>run(async()=>{await navigator.clipboard.writeText(endpoint);notice=version+' 地址已复制'})}>复制地址</button>
           </div>
         {/if}
       </div>
     {/each}
   </div>
   <div class="access" role="group" aria-labelledby="access-title">
     <h3 id="access-title">允许访问的 API 分组</h3>
     <small>IPv4 和 IPv6 共用下方权限。选中后，组内已启用的密钥可按本组提示词和模型权限调用。</small>
     <div class="group-options">
       {#each state.groups as g}
         <label><input type="checkbox" bind:group={draft.groups} value={g.id}>{g.name}</label>
       {:else}
         <p>先创建上游渠道和 API 分组，再选择允许访问的分组。</p>
         <button type="button" on:click={()=>go('channels')}>上游渠道</button>
         <button type="button" on:click={()=>go('groups')}>API 分组</button>
       {/each}
     </div>
   </div>
   <div class="gateway-actions">
     {#if dirty}<small>有未保存的修改</small>{/if}
     <button class="primary" disabled={lanBusy}>{lanBusy?'正在应用…':'保存并应用'}</button>
   </div>
 </form>
 {/if}
 </section>
 {:else if page==='logs'}
 <section><div class="row">{#each Object.entries(filters) as [k,v]}<label>{v}<input bind:value={query[k]} placeholder="留空查看全部"></label>{/each}<button class="primary" on:click={loadLogs}>查询</button></div>
 <table><thead><tr>{#each ['时间 UTC','分组','密钥','渠道','模型','状态','耗时 ms'] as title}<th>{title}</th>{/each}</tr></thead><tbody>{#each logs as l}<tr>{#each [l.ts,l.group_name,l.key_name,l.channel_name,l.model,l.status,l.ms] as val}<td>{val}</td>{/each}</tr>{/each}</tbody></table>
 {#if !logs.length}<p>暂无匹配记录。通过网关发起调用后，可在这里查看耗时和结果。</p>{/if}</section>
 {:else}
 <section class="split"><div class="list">
 {#if page==='models'}
 <button class="primary" disabled={savingModel} on:click={pickModel}>＋ 添加模型路径</button>
 <small>选择 .basalt 文件，保留在原位置。</small>
 {:else}<button class="primary" on:click={()=>edit(null)}>＋ 新建{titles[page]}</button>{/if}
 {#each state[page] as row}
 <button class:active={draft.name===row.name} on:click={()=>edit(row)}>{row.name}
 <small>{page==='groups'?modes[row.mode]:page==='models'?(row.running?'进程运行中':'本地配置'):row.enabled?'已启用':'已停用'}</small></button>
 {/each}
 </div>
 {#if page==='models'}
 {#if draft.config}
   <ModelSettings bind:model={draft} bind:dirty saved={state.models.find(m=>m.name===draft.name)}
      save={saveModel} saving={savingModel} {launch}/>
 {/if}
 {:else}
 <form on:submit|preventDefault={save} on:input={e=>{if(!e.target.closest('.example'))dirty=true;preview=[]}} on:change={e=>{if(!e.target.closest('.example'))dirty=true;preview=[]}}>
 <label>名称<small>用于在列表和请求日志中识别这项配置。</small><input required bind:value={draft.name}></label>
 {#if page==='channels'}
 <label>上游地址<small>填写以 /v1 结尾的服务地址，网关会追加 /chat/completions。</small><input required type="url" bind:value={draft.url}></label>
 <label>模型 ID<small>按上游接受的名称填写，多个模型用英文逗号隔开。</small><input required value={draft.models.join(',')} on:change={e=>draft.models=e.target.value.split(',').map(x=>x.trim()).filter(Boolean)}></label>
 {:else if page==='groups'}
 <label>上游渠道<small>本组请求转发到此渠道。</small><select required bind:value={draft.channel} on:change={()=>draft.models=[]}>{#each state.channels as c}<option value={c.id}>{c.name}</option>{/each}</select></label>
 <fieldset><legend>允许调用的模型</legend><small>勾选后，该组客户端才能看到和使用模型。</small>
 {#each channel?.models||[] as m}<label><input type="checkbox" value={m} bind:group={draft.models}>{m}</label>{/each}</fieldset>
 <label>本组系统提示词<small>每次请求由服务端加入，修改后下一次调用生效。</small><textarea rows="5" bind:value={draft.prompt}></textarea></label>
 <label>注入顺序<small>设置和客户端 system、developer 指令的先后关系。仅用服务端时移除客户端指令。</small><select bind:value={draft.mode}>{#each Object.entries(modes) as [k,v]}<option value={k}>{v}</option>{/each}</select></label>
 {:else}
 <label>所属分组<small>同一 API 地址通过 Key 区分提示词和模型权限。</small><select required bind:value={draft.group_id}>{#each state.groups as g}<option value={g.id}>{g.name}</option>{/each}</select></label>
 <button type="button" on:click={()=>navigator.clipboard.writeText(base)}>复制地址 · {base}</button>
 {#if lanBase&&state.lan.groups.includes(draft.group_id)}
 <button type="button" on:click={()=>navigator.clipboard.writeText(lanBase)}>复制局域网地址 · {lanBase}</button>
 {/if}
 {#if lanBase6&&state.lan.groups.includes(draft.group_id)}
 <button type="button" on:click={()=>navigator.clipboard.writeText(lanBase6)}>复制 IPv6 地址 · {lanBase6}</button>
 {/if}
 {/if}
 {#if page!=='groups'}
 <label>{page==='keys'?'客户端 Key':'上游凭据'}<small>{draft.id?'默认保留原值，输入新值后保存即可替换。':page==='keys'?'可自定义可见 ASCII 字符，长度不限，留空自动生成。':'用于访问上游，无鉴权可留空。'}</small>
 <input type={show?'text':'password'} autocomplete="off" value={draft.secret??''} placeholder={draft.id?'••••••••':''} on:input={e=>draft.secret=e.target.value}></label>
 <div class="row"><button type="button" on:click={()=>run(async()=>{if(draft.id&&!show)draft.secret=await secret(page,draft);show=!show})}>{show?'隐藏':'显示'}</button>
 <button type="button" on:click={()=>run(async()=>{await navigator.clipboard.writeText(draft.id?await secret(page,draft):draft.secret||'');notice='已复制'})}>复制密钥</button></div>
 <label class="switch-row">
   <span>启用{page==='keys'?'客户端密钥':'上游渠道'}<small>关闭并保存后，该{page==='keys'?'密钥':'渠道'}会拒绝新请求。</small></span>
   <input type="checkbox" role="switch" bind:checked={draft.enabled}>
 </label>
 {/if}
 <button class="primary">保存{titles[page]}</button>
 {#if page==='groups'}
 <hr><h3>转发预览</h3>
 <label class="example">客户端系统消息<small>可留空，用于验证指令顺序。</small><input bind:value={instruction}></label>
 <label class="example">示例消息<small>只组装消息，不调用模型。</small><input bind:value={sample}></label>
 <button type="button" on:click={renderPreview}>预览最终消息</button>
 {#if preview.length}<pre>{JSON.stringify(preview,null,2)}</pre>{/if}
 {/if}
 </form>
 {/if}
 </section>
 {/if}
 </main>
</div>
