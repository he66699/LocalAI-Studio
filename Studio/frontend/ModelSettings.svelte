<script>
 export let model
 export let saved
 export let save
 export let launch
 export let dirty
 export let saving
 const basic=[
   ['max-context','上下文长度 · tokens','输入和输出共用，最高 1,048,576。增大后会占用更多显存。',1,1048576],
   ['max-running','最大并发数','同时处理 1–64 个请求，其余排队。单人使用可选 1。',1,64],
   ['kv','KV 缓存精度','INT8 节省显存，FP16 保留更高精度。',['int8','fp16']],
   ['vision','视觉模块','按需加载适合偶尔看图，纯文本可关闭。',['dynamic','off','cpu']],
   ['resident-budget-gib','专家常驻预算 · GiB','限制专家权重占用的内存，支持小数。',0],
   ['vram-reserve-mib','显存预留 · MiB','为计算和其他程序留出显存，至少 256 MiB。',256],
   ['ram-reserve-mib','系统内存预留 · MiB','为其他程序保留内存。设为 0 会关闭内存保护。',0],
   ['ple-io','PLE 查表方式','直接读取按需访问磁盘，内存模式会常驻整张表。',['direct','ram']]
 ]
 const advanced=[
   ['gpu','GPU 编号','按 NVIDIA 设备编号选择，第一块为 0。',0],
   ['ple-row-cache','PLE 缓存行数','增大可缓存更多已读取的行，也会增加内存占用。',0],
   ['prompt-cache','提示词缓存数量','每个会话保留的检查点数量，0 表示从头读取。',0],
   ['checkpoint-pool-mib','检查点内存池 · MiB','为所有并发会话的检查点分配共享内存。',0],
   ['conversation-cache-disk-mib','会话磁盘缓存 · MiB','限制暂存会话的磁盘用量，0 表示关闭。',0],
   ['expert-profile-save-every','专家分布保存间隔 · 分钟','控制专家分布记录的写入频率，0 表示仅退出时保存。',0]
 ]
 const toggles=[
   ['fit-max-tokens','自动调整输出上限','请求的输出长度超出剩余上下文时，自动缩短输出。'],
   ['resident-experts','专家驻留内存','尽量将显存放不下的专家保留在系统内存。']
 ]
 const labels={dynamic:'按需加载',off:'关闭',cpu:'CPU',direct:'直接读取',ram:'常驻内存',int8:'INT8',fp16:'FP16'}
 function restore(values){
   model.values={...values}
 }
 $: dirty=Object.keys(saved.values).some(k=>model.values[k]!==saved.values[k])
 function preview(config,values){
   const next=structuredClone(config)
   for(const [key,value] of Object.entries(values)){
     const section=key in next.models[0]?next.models[0]:next.engine
     section[key]=value
   }
   return JSON.stringify(next,null,2)
 }
</script>
<form class="model-settings" on:submit|preventDefault={save}>
 <div>
   <h3>{model.name}</h3>
   <small>{model.exists?'配置仅用于当前模型，下次启动时生效。':'找不到本地模型文件。'}</small>
 </div>
 <div class="actions">
   <button class="primary" disabled={saving||!dirty}>{saving?'保存中…':'保存参数'}</button>
   <button type="button" disabled={saving||!dirty} on:click={()=>restore(saved.values)}>撤销修改</button>
   <button type="button" disabled={saving} on:click={()=>restore(model.defaults)}>恢复原始参数</button>
   <button type="button" disabled={saving||dirty||(!model.exists&&!model.running)} on:click={launch}>{model.running?'停止模型':'启动模型'}</button>
   <button type="button" on:click={()=>navigator.clipboard.writeText(model.name)}>复制名称</button>
   {#if dirty}<small>未保存，启动前请先保存或撤销。</small>{/if}
 </div>
 {#each [basic,advanced] as fields,i}
   <details open={i===0}>
     <summary>{i===0?'常用参数':'进阶设置'}</summary>
     <div class="fields">
       {#each fields as [key,title,hint,choice,max]}
         <label>{title}
           {#if Array.isArray(choice)}
             <select name={key} bind:value={model.values[key]} disabled={saving}>
               {#each choice as option}<option value={option}>{labels[option]}</option>{/each}
             </select>
           {:else if key==='gpu'}
             <input name={key} required pattern="[0-9]+" inputmode="numeric" bind:value={model.values[key]} disabled={saving}/>
           {:else}
             <input name={key} required type="number" min={choice} max={max??2147483647} step={key==='resident-budget-gib'?'any':1} bind:value={model.values[key]} disabled={saving}/>
           {/if}
           <small>{hint}</small>
         </label>
       {/each}
       {#if i===1}
         {#each toggles as [key,title,hint]}
           <label class="switch-row"><span>{title}<small>{hint}</small></span>
             <input name={key} type="checkbox" role="switch" bind:checked={model.values[key]} disabled={saving}/>
           </label>
         {/each}
       {/if}
     </div>
   </details>
 {/each}
 <details><summary>启动命令与配置预览</summary>
   <pre>{model.command.map(s=>s.includes(' ')?JSON.stringify(s):s).join(' ')}</pre>
   <pre>{preview(model.config,model.values)}</pre>
 </details>
</form>
<style>
 .model-settings{container-type:inline-size;grid-template-columns:minmax(0,1fr);align-self:start}
 .actions{display:flex;flex-wrap:wrap;align-items:center;gap:9px;position:sticky;top:0;background:white;padding:10px 0;z-index:1}
 summary{font-weight:600;font-size:17px;cursor:pointer;padding:14px 0}
 details{border-top:1px solid #ddd}
 .fields{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:14px 28px}
 .fields input:not([type=checkbox]),.fields select{margin:7px 0}
 @container(max-width:670px){.fields{grid-template-columns:minmax(0,1fr)}}
</style>
