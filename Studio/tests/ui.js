(async()=>{
 const wait=()=>new Promise(r=>setTimeout(r,150))
 function click(text){
   const el=[...document.querySelectorAll('button')].find(b=>b.innerText.trim()===text)
   if(!el)throw Error(text+' '+document.body.innerText.slice(0,300))
   el.click()
 }
 function set(el,value){
   el.value=value
   el.dispatchEvent(new Event('input',{bubbles:true}))
   el.dispatchEvent(new Event('change',{bubbles:true}))
 }
 window.confirm=()=>true
 const get=async()=>await (await fetch('/studio/state',{headers:{'X-Studio-Session':window.studioToken}})).json()
 const restore=document.querySelector('[aria-label="还原"]')
 if(!restore)throw Error('missing maximized window controls')
 restore.click()
 await wait();await wait()
 const maximize=document.querySelector('[aria-label="最大化"]')
 if(!maximize)throw Error('restore failed')
 maximize.click()
 await wait();await wait()
 if(!document.querySelector('[aria-label="还原"]'))throw Error('maximize failed')
 if(getComputedStyle(document.querySelector('header')).getPropertyValue('app-region')!=='drag')throw Error('missing drag region')
 const initial=await get()
 if(!initial.channels.length){
   for(const [type,name,key] of [['上游渠道','模拟'],['API 分组','编程'],['API 分组','翻译'],['客户端密钥','A','x'],['客户端密钥','B','b'.repeat(512)]]){
     click(type);await wait()
     click('＋ 新建'+type);await wait()
     const form=document.querySelector('form')
     const inputs=form.querySelectorAll('input')
     set(inputs[0],name)
     if(type==='上游渠道'){set(inputs[1],'http://127.0.0.1:18999/v1');set(inputs[2],'mock')}
     if(type==='API 分组'){form.querySelector('input[type=checkbox]').click();set(form.querySelector('textarea'),name)}
     if(key){
       const sel=form.querySelector('select')
       sel.selectedIndex=key==='x'?0:1
       sel.dispatchEvent(new Event('change',{bubbles:true}))
       set(form.querySelector('input[type=password]'),key)
     }
     click('保存'+type);await wait()
     if(document.querySelector('[role=alert]'))throw Error(document.querySelector('[role=alert]').innerText)
   }
 }
 const cfg=await get()
 if(cfg.keys.length!==2||cfg.groups.length!==2||cfg.keys[0].group_id===cfg.keys[1].group_id)throw Error('group bindings')
 for(const title of ['本地模型','上游渠道','API 分组','客户端密钥','局域网关','请求日志','新建对话']){
   click(title);await wait()
   const switches=document.querySelectorAll('input[role="switch"]')
   const expected={'本地模型':2,'上游渠道':1,'客户端密钥':1,'局域网关':2}
   if(switches.length!==(expected[title]||0))throw Error('switch count '+title)
   for(const control of switches){
     const style=getComputedStyle(control)
     if(style.width!=='44px'||style.height!=='24px'||parseFloat(style.borderRadius)<12)
       throw Error('switch shape '+title)
     if(control.disabled)continue
     const original=control.checked
     control.click();await wait()
     if(control.checked===original)throw Error('switch toggle '+title)
     control.click();await wait()
     if(control.checked!==original)throw Error('switch restore '+title)
   }
   if(title==='本地模型'){
     const input=document.querySelector('[name="max-context"]')
     const before=(await get()).models
     set(input,'64000');await wait()
     click('刷新');await wait()
     if(input.value!=='64000')throw Error('lost model draft')
     click('保存参数');await wait()
     const after=(await get()).models
     if(after[0].config.models[0]['max-context']!==64000||after[1].config.models[0]['max-context']!==before[1].config.models[0]['max-context'])throw Error('model isolation')
     click('恢复原始参数');await wait()
     click('保存参数');await wait()
     if((await get()).models[0].values['max-context']!==before[0].defaults['max-context'])throw Error('model reset')
   }
   if(title==='局域网关'){
     const panel=document.querySelector('.gateway')
     const [v4,v6]=panel.querySelectorAll('.protocol')
     const saveButton=panel.querySelector('.gateway-actions button')
     if(v4.offsetTop!==v6.offsetTop||saveButton.offsetWidth>220||panel.scrollWidth>panel.clientWidth+1)
       throw Error('wide gateway layout')
     const inputs=panel.querySelectorAll('input[type=number]')
     set(inputs[0],'18091')
     panel.style.width='660px'
     await wait()
     if(v6.offsetTop<=v4.offsetTop||inputs[0].value!=='18091'||inputs[1].value==='18091'||panel.scrollWidth>panel.clientWidth+1)
       throw Error('narrow gateway layout')
     panel.style.width=''
   }
   if(document.documentElement.scrollWidth>innerWidth||document.querySelector('main').scrollWidth>document.querySelector('main').clientWidth+1)throw Error('overflow '+title)
 }
 for(const x of [innerWidth-20,20]){
   document.querySelector('.brand').dispatchEvent(new PointerEvent('pointerdown',{bubbles:true}))
   window.dispatchEvent(new PointerEvent('pointermove',{clientX:x}))
   window.dispatchEvent(new PointerEvent('pointerup'))
   await wait()
   document.querySelector('.resize').dispatchEvent(new PointerEvent('pointerdown'))
   window.dispatchEvent(new PointerEvent('pointermove',{clientX:x===20?250:innerWidth-250}))
   window.dispatchEvent(new PointerEvent('pointerup'))
   await wait()
   if(localStorage.width!=='250'||localStorage.side!==(x===20?'left':'right'))throw Error('sidebar')
 }
 const composer=document.querySelector('.compose textarea')
 set(composer,'测试流式消息')
 await wait()
 document.querySelector('[aria-label=发送]').click()
 await wait();await wait()
 if(!document.querySelector('article:last-of-type')?.textContent.includes('模拟回复'))throw Error('stream failed '+document.body.innerText.slice(-240))
 click('新建对话');await wait()
 document.querySelector('.recent button').click();await wait()
 if(!document.querySelector('article:last-of-type')?.textContent.includes('模拟回复'))throw Error('history failed')
 return 'UI PASS'
})()
