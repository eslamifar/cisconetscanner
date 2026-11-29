import { useEffect, useRef, useState, type FormEvent } from 'react'
import cytoscape, { type ElementDefinition } from 'cytoscape'
import { Activity, AlertCircle, CheckCircle2, Clock3, Eye, EyeOff, History, Info, List, Network, Pencil, Plus, Radar, RefreshCw, Share2, ShieldCheck, Trash2, X } from 'lucide-react'

type SubmitState = 'idle' | 'sending' | 'success' | 'error'
type CiscoInterface = { name: string; ipAddress: string; status: string; protocol: string; description?: string; switchportMode: string; accessVlan?: number; nativeVlan?: number; allowedVlans?: string }
type CiscoVlan = { id: number; name: string; status: string }
type CiscoDevice = { hostname: string; managementIp: string; model?: string; serialNumber?: string; osVersion?: string; uptime?: string; interfaceCount: number; activeInterfaceCount: number; interfaces: CiscoInterface[]; vlans: CiscoVlan[]; status: string; errorMessage?: string }
type CiscoLink = { sourceDevice: string; sourceIp: string; sourcePort: string; targetDevice: string; targetIp?: string; targetPort: string; protocol: string }
type CiscoNetwork = { devices: CiscoDevice[]; links: CiscoLink[]; discoveredCount: number; failedCount: number }
type DiscoveryJob = { jobId: string; operationId: string; revision: number; name: string; ipAddress: string; status: string; stage: string; createdAt: string; completedAt?: string; device?: CiscoDevice; network?: CiscoNetwork; errorCode?: string; errorMessage?: string }
type DiscoverySummary = { jobId: string; operationId: string; revision: number; revisionCount: number; name: string; ipAddress: string; status: string; stage: string; createdAt: string; completedAt?: string; discoveredCount: number; failedCount: number }
type CredentialDraft = { id: number; username: string; password: string; enablePassword: string }

export default function App() {
  const [isOpen, setOpen] = useState(false)
  const [showPassword, setShowPassword] = useState(false)
  const [submitState, setSubmitState] = useState<SubmitState>('idle')
  const [job, setJob] = useState<DiscoveryJob | null>(null)
  const [historyOpen, setHistoryOpen] = useState(false)
  const [history, setHistory] = useState<DiscoverySummary[]>([])
  const [credentials, setCredentials] = useState<CredentialDraft[]>([{ id: 1, username: '', password: '', enablePassword: '' }])

  async function loadHistory() {
    try { const response = await fetch('/api/topology/discover'); if (response.ok) setHistory(await response.json() as DiscoverySummary[]) } catch { /* API availability is shown when the user submits. */ }
  }

  useEffect(() => { void loadHistory() }, [])
  useEffect(() => { if (job && ['completed', 'failed', 'credentials_required'].includes(job.status)) void loadHistory() }, [job?.status])

  useEffect(() => {
    if (!job || ['completed', 'failed', 'credentials_required'].includes(job.status)) return
    const timer = window.setInterval(async () => {
      try {
        const response = await fetch(`/api/topology/discover/${job.jobId}`)
        if (response.ok) setJob(await response.json() as DiscoveryJob)
      } catch { /* A temporary polling failure must not erase the current job. */ }
    }, 1200)
    return () => window.clearInterval(timer)
  }, [job?.jobId, job?.status])

  async function startDiscovery(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const data = new FormData(form)
    setSubmitState('sending')
    try {
      const response = await fetch('/api/topology/discover', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: data.get('name'), ipAddress: data.get('ipAddress'), port: Number(data.get('port')), username: credentials[0].username, password: credentials[0].password, enablePassword: credentials[0].enablePassword || null, credentials: credentials.map(item => ({ username: item.username, password: item.password, enablePassword: item.enablePassword || null })), maxDepth: Number(data.get('depth')), discoveryProtocol: data.get('protocol') }),
      })
      if (!response.ok) throw new Error()
      const result = await response.json() as DiscoveryJob
      setJob(result)
      form.reset()
      setCredentials([{ id: Date.now(), username: '', password: '', enablePassword: '' }])
      setSubmitState('success')
    } catch {
      setSubmitState('error')
    }
  }

  function openForm() { setSubmitState('idle'); setOpen(true) }
  function updateCredential(id: number, field: keyof Omit<CredentialDraft, 'id'>, value: string) { setCredentials(items => items.map(item => item.id === id ? { ...item, [field]: value } : item)) }
  function addCredential() { setCredentials(items => [...items, { id: Date.now(), username: '', password: '', enablePassword: '' }]) }
  function removeCredential(id: number) { setCredentials(items => items.length === 1 ? items : items.filter(item => item.id !== id)) }
  async function openSavedJob(jobId: string) { const response = await fetch(`/api/topology/discover/${jobId}`); if (response.ok) { setJob(await response.json() as DiscoveryJob); setHistoryOpen(false) } }
  async function renameJob(jobId: string, name: string) { const response = await fetch(`/api/topology/discover/${jobId}`, { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ name }) }); if (response.ok) { const updated = await response.json() as DiscoveryJob; if (job?.jobId === jobId) setJob(updated); await loadHistory() } }
  async function deleteJob(jobId: string) { const response = await fetch(`/api/topology/discover/${jobId}`, { method: 'DELETE' }); if (response.ok) { if (job?.jobId === jobId) setJob(null); await loadHistory() } }
  async function rerunJob() { if (!job) return; const response = await fetch(`/api/topology/discover/${job.jobId}/rerun`, { method: 'POST' }); if (response.ok) { setJob(await response.json() as DiscoveryJob); await loadHistory() } else { const error = await response.json().catch(() => null) as { message?: string } | null; window.alert(error?.message || 'امکان بررسی مجدد وجود ندارد.') } }

  return <main dir="rtl">
    <nav className="topbar">
      <div className="brand"><Network/><span>CiscoScope</span></div>
      <div className="top-actions"><button onClick={() => { void loadHistory(); setHistoryOpen(true) }}><History/> تاریخچه <b>{history.length}</b></button><span className="environment"><i/> شبکه محلی</span></div>
    </nav>

    <section className={`workspace ${job ? 'has-job' : ''}`}>
      {!job ? <div className="intro">
        <span className="intro-icon"><Radar/></span>
        <p className="eyebrow">کشف توپولوژی شبکه</p>
        <h1>اولین تجهیز Cisco را معرفی کنید</h1>
        <p className="description">برنامه از این نقطه شروع می‌کند، همسایه‌ها را از طریق CDP و LLDP می‌شناسد و ارتباط‌های شبکه را مرحله‌به‌مرحله ترسیم می‌کند.</p>
        <button className="primary" onClick={openForm}><Plus/> شروع کشف جدید</button>
        <div className="security-note"><ShieldCheck/><span>اطلاعات ورود فقط برای برقراری ارتباط با تجهیزات استفاده می‌شود و در مرورگر ذخیره نخواهد شد.</span></div>
      </div> : <div className="job-view">
        <div className="job-heading"><span className="job-icon"><Radar/></span><div><p className="eyebrow">عملیات کشف شبکه · اجرای {job.revision}</p><h1>{job.name}</h1><p>هر بررسی مجدد به‌عنوان اجرای تازه در تاریخچه همین عملیات ذخیره می‌شود.</p></div><div className="job-actions"><button className="primary compact secondary-action" onClick={() => void rerunJob()} disabled={!['completed','failed','credentials_required'].includes(job.status)}><RefreshCw/> بررسی مجدد</button><button className="primary compact" onClick={openForm}><Plus/> کشف جدید</button></div></div>
        <section className="job-card">
          <JobStatus job={job}/>
          <dl><div><dt>IP تجهیز اولیه</dt><dd>{job.ipAddress}</dd></div><div><dt>زمان ثبت</dt><dd>{new Date(job.createdAt).toLocaleTimeString('fa-IR', { hour: '2-digit', minute: '2-digit' })}</dd></div><div><dt>شناسه عملیات</dt><dd className="job-id">{job.jobId}</dd></div></dl>
          <RevisionTimeline jobId={job.jobId} activeId={job.jobId} onOpen={openSavedJob}/>
          {job.network ? <NetworkResult network={job.network} operationId={job.operationId || job.jobId}/> : job.device ? <DeviceResult device={job.device}/> : job.errorMessage ? <div className="error-note"><AlertCircle/><div><strong>اتصال یا دریافت اطلاعات ناموفق بود</strong><p>{job.errorMessage}</p><small>کد خطا: {job.errorCode}</small></div></div> : <div className="implementation-note working"><Activity/><div><strong>عملیات SSH در حال اجرا است</strong><p>صفحه وضعیت را به‌صورت خودکار از Backend دریافت می‌کند.</p></div></div>}
        </section>
      </div>}
    </section>

    {isOpen && <div className="modal-backdrop" onMouseDown={e => e.target === e.currentTarget && setOpen(false)}>
      <section className="discovery-modal" role="dialog" aria-modal="true" aria-labelledby="discovery-title">
        <div className="modal-head">
          <div><span className="modal-icon"><Network/></span><div><h2 id="discovery-title">شروع کشف جدید</h2><p>اطلاعات اولین Switch یا Router را وارد کنید.</p></div></div>
          <button className="icon-button" aria-label="بستن" onClick={() => setOpen(false)}><X/></button>
        </div>
        {submitState === 'success' ? <div className="result-state"><span><Activity/></span><h3>درخواست کشف ثبت شد</h3><p>وضعیت درخواست اکنون در صفحه اصلی قابل مشاهده است.</p><button className="primary" onClick={() => setOpen(false)}>مشاهده وضعیت</button></div> :
        <form onSubmit={startDiscovery}>
          <div className="form-grid">
            <label className="wide"><span>نام عملیات</span><input name="name" placeholder="برای مثال: شبکه ساختمان مرکزی" maxLength={200} required/><small>این نام در تاریخچه عملیات‌ها نمایش داده می‌شود.</small></label>
            <label className="wide"><span>آدرس IP مدیریت</span><input name="ipAddress" inputMode="decimal" placeholder="192.168.1.1" pattern="^(?:[0-9]{1,3}\.){3}[0-9]{1,3}$" required autoFocus/><small>IP اولین تجهیزی که از این سیستم قابل دسترسی است.</small></label>
            <label><span>پورت SSH</span><input name="port" type="number" min="1" max="65535" defaultValue="22" required/></label>
            <div className="wide credential-profiles">
              <div className="credential-heading"><div><strong>حساب‌های SSH</strong><small>برای هر دستگاه به‌ترتیب امتحان می‌شوند؛ هر تعداد حساب لازم است اضافه کنید.</small></div><button type="button" onClick={addCredential}><Plus/> افزودن حساب</button></div>
              {credentials.map((credential, index) => <fieldset key={credential.id} className="credential-card">
                <legend>حساب {index + 1}{index === 0 ? ' (اصلی)' : ''}</legend>
                <label><span>نام کاربری</span><input value={credential.username} onChange={e => updateCredential(credential.id, 'username', e.target.value)} autoComplete={index === 0 ? 'username' : 'off'} placeholder="network-admin" required/></label>
                <label><span>رمز عبور</span><div className="password-field"><input value={credential.password} onChange={e => updateCredential(credential.id, 'password', e.target.value)} type={showPassword ? 'text' : 'password'} autoComplete={index === 0 ? 'current-password' : 'off'} required/>{index === 0 && <button type="button" aria-label="نمایش یا مخفی‌کردن رمز" onClick={() => setShowPassword(v => !v)}>{showPassword ? <EyeOff/> : <Eye/>}</button>}</div></label>
                <label><span>رمز Enable (اختیاری)</span><input value={credential.enablePassword} onChange={e => updateCredential(credential.id, 'enablePassword', e.target.value)} type={showPassword ? 'text' : 'password'} autoComplete="off"/></label>
                {credentials.length > 1 && <button className="remove-credential" type="button" onClick={() => removeCredential(credential.id)}><Trash2/> حذف حساب</button>}
              </fieldset>)}
            </div>
            <label><span>حداکثر عمق کشف</span><input name="depth" type="number" min="1" max="20" defaultValue="5"/></label>
            <label><span>پروتکل همسایگی</span><select name="protocol" defaultValue="both"><option value="both">CDP و LLDP</option><option value="cdp">فقط CDP</option><option value="lldp">فقط LLDP</option></select></label>
          </div>
          <label className="check-row"><input type="checkbox" required/><span>برای بررسی این تجهیز و همسایه‌های آن مجوز دارم.</span></label>
          {submitState === 'error' && <p className="form-message error">Backend در دسترس نیست. پروژه CiscoTopology.Api را در VS2022 اجرا کنید و دوباره تلاش کنید.</p>}
          <div className="modal-actions"><button type="button" className="cancel" onClick={() => setOpen(false)}>انصراف</button><button type="submit" disabled={submitState === 'sending'}>{submitState === 'sending' ? 'در حال اتصال…' : <><Activity/> شروع عملیات کشف</>}</button></div>
        </form>}
      </section>
    </div>}
    {historyOpen && <HistoryModal items={history} onClose={() => setHistoryOpen(false)} onOpen={openSavedJob} onRename={renameJob} onDelete={deleteJob}/>} 
  </main>
}

function JobStatus({ job }: { job: DiscoveryJob }) {
  const completed = job.status === 'completed'
  const failed = job.status === 'failed' || job.status === 'credentials_required'
  return <div className={`job-status ${completed ? 'done' : failed ? 'failed' : 'running'}`}>
    <span>{completed ? <CheckCircle2/> : failed ? <AlertCircle/> : <Clock3/>}</span>
    <div><strong>{job.stage}</strong><p>{completed ? 'اطلاعات واقعی دستگاه با موفقیت دریافت شد.' : failed ? 'برای ادامه، خطای زیر را بررسی کنید.' : 'لطفاً تا پایان عملیات این صفحه را باز نگه دارید.'}</p></div>
    <i>{completed ? 'تکمیل‌شده' : failed ? 'ناموفق' : 'در حال اجرا'}</i>
  </div>
}

function DeviceResult({ device }: { device: CiscoDevice }) {
  return <div className="device-result">
    <div className="device-title"><Network/><div><strong>{device.hostname}</strong><span>{device.model || 'مدل نامشخص'} · {device.osVersion || 'نسخه نامشخص'}</span></div></div>
    <div className="device-facts"><div><span>Serial Number</span><strong>{device.serialNumber || '—'}</strong></div><div><span>Uptime</span><strong>{device.uptime || '—'}</strong></div><div><span>Interfaceها</span><strong>{device.interfaceCount}</strong></div><div><span>Interface فعال</span><strong>{device.activeInterfaceCount}</strong></div></div>
    {device.vlans.length > 0 && <div className="interfaces"><h3>VLANهای دستگاه</h3><div className="interfaces-scroll"><table className="vlan-table"><thead><tr><th>VLAN ID</th><th>نام VLAN</th><th>وضعیت</th></tr></thead><tbody>{device.vlans.map(vlan => <tr key={vlan.id}><td>{vlan.id}</td><td>{vlan.name}</td><td>{vlan.status}</td></tr>)}</tbody></table></div></div>}
    <div className="interfaces"><h3>Interfaceهای دستگاه</h3><div className="interfaces-scroll"><table><thead><tr><th>Interface</th><th>Description</th><th>نوع پورت</th><th>VLAN</th><th>Native VLAN</th><th>Allowed VLANs</th><th>IP Address</th><th>Status</th><th>Protocol</th></tr></thead><tbody>{device.interfaces.map(item => <tr key={item.name}><td>{item.name}</td><td>{item.description || '—'}</td><td><ModeBadge mode={item.switchportMode}/></td><td>{item.accessVlan ?? '—'}</td><td>{item.nativeVlan ?? '—'}</td><td>{item.allowedVlans || '—'}</td><td>{item.ipAddress}</td><td><span className={item.status.toLowerCase() === 'up' ? 'up' : 'down'}>{item.status}</span></td><td>{item.protocol}</td></tr>)}</tbody></table></div></div>
  </div>
}

function ModeBadge({ mode }: { mode: string }) {
  const label = mode === 'access' ? 'Access (Endpoint)' : mode === 'trunk' ? 'Trunk' : mode === 'routed' ? 'Routed' : mode === 'svi' ? 'SVI' : 'نامشخص'
  return <span className={`mode ${mode}`}>{label}</span>
}

function NetworkResult({ network, operationId }: { network: CiscoNetwork; operationId: string }) {
  const [tab, setTab] = useState<'topology' | 'summary' | 'devices'>('topology')
  const ciscoIps = new Set(network.devices.map(x => x.managementIp))
  const externalCount = new Set(network.links.filter(x => !x.targetIp || !ciscoIps.has(x.targetIp)).map(x => x.targetIp || x.targetDevice)).size
  return <div className="network-result">
    <div className="result-tabs" role="tablist">
      <button className={tab === 'topology' ? 'active' : ''} onClick={() => setTab('topology')}><Share2/> توپولوژی شبکه</button>
      <button className={tab === 'summary' ? 'active' : ''} onClick={() => setTab('summary')}><Info/> اطلاعات اولیه</button>
      <button className={tab === 'devices' ? 'active' : ''} onClick={() => setTab('devices')}><List/> دستگاه‌های کشف‌شده</button>
    </div>

    {tab === 'topology' && <section className="tab-panel topology-panel"><div className="panel-heading"><div><h3>شمای گرافیکی ارتباط‌ها</h3><p>چیدمان بین همه بررسی‌های مجدد این عملیات مشترک و ثابت است.</p></div><div className="legend"><span><i className="cisco"/>Cisco</span><span><i className="external"/>سایر تجهیزات</span></div></div>{network.links.length ? <TopologyGraph network={network} storageId={operationId}/> : <p className="empty-links">هیچ همسایه‌ای از CDP یا LLDP گزارش نشد.</p>}</section>}

    {tab === 'summary' && <section className="tab-panel">
      <div className="network-stats"><div><span>Ciscoهای کشف‌شده</span><strong>{network.discoveredCount}</strong></div><div><span>اتصال ناموفق به Cisco</span><strong>{network.failedCount}</strong></div><div><span>لینک‌های فیزیکی CDP/LLDP</span><strong>{network.links.length}</strong></div><div><span>همسایه‌های غیر Cisco</span><strong>{externalCount}</strong></div></div>
      <section className="connections"><h3>اطلاعات لینک‌های کشف‌شده</h3>{network.links.length ? <div className="interfaces-scroll"><table><thead><tr><th>دستگاه مبدأ</th><th>پورت مبدأ</th><th>دستگاه مقصد</th><th>پورت مقصد</th><th>IP مقصد</th><th>پروتکل</th></tr></thead><tbody>{network.links.map((link, index) => <tr key={`${link.sourceIp}-${link.sourcePort}-${index}`}><td><strong>{link.sourceDevice}</strong><small>{link.sourceIp}</small></td><td>{link.sourcePort}</td><td><strong>{link.targetDevice}</strong></td><td>{link.targetPort}</td><td>{link.targetIp || 'نامشخص'}</td><td><span className="protocol-badge">{link.protocol}</span></td></tr>)}</tbody></table></div> : <p className="empty-links">هیچ ارتباطی گزارش نشده است.</p>}</section>
    </section>}

    {tab === 'devices' && <section className="tab-panel devices-section"><h3>فهرست Ciscoهای کشف‌شده</h3>{network.devices.map((device, index) => <details key={`${device.managementIp}-${index}`} open={index === 0}><summary><span><strong>{device.hostname}</strong><small>{device.managementIp} · {device.model || 'مدل نامشخص'}</small></span><i className={device.status}>{device.status === 'online' ? 'آنلاین' : 'ناموفق'}</i></summary>{device.status === 'online' ? <DeviceResult device={device}/> : <div className="error-note"><AlertCircle/><div><strong>اتصال به این Cisco انجام نشد</strong><p>{device.errorMessage}</p></div></div>}</details>)}</section>}
  </div>
}

function TopologyGraph({ network, storageId }: { network: CiscoNetwork; storageId: string }) {
  const container = useRef<HTMLDivElement>(null)
  const signature = [...network.devices.map(x => x.managementIp), ...network.links.map(x => `${x.sourceIp}|${x.sourcePort}|${x.targetIp || x.targetDevice}|${x.targetPort}`)].sort().join(';')
  useEffect(() => {
    if (!container.current) return
    const storageKey = `ciscoscope-layout:${storageId}`
    let saved: Record<string, { x: number; y: number }> = {}
    try { saved = JSON.parse(localStorage.getItem(storageKey) || '{}') as Record<string, { x: number; y: number }> } catch { saved = {} }
    const deviceIps = new Set(network.devices.map(x => x.managementIp))
    const elements: ElementDefinition[] = network.devices.map(device => ({ data: { id: device.managementIp, label: `${device.hostname}\n${device.managementIp}`, kind: device.status === 'online' ? 'cisco' : 'failed' }, position: saved[device.managementIp] }))
    const externalNodes = new Map<string, { id: string; label: string }>()
    network.links.forEach(link => { const id = link.targetIp && deviceIps.has(link.targetIp) ? link.targetIp : `external:${link.targetIp || link.targetDevice}`; if (!deviceIps.has(id)) externalNodes.set(id, { id, label: `${link.targetDevice}\n${link.targetIp || ''}` }) })
    externalNodes.forEach(node => elements.push({ data: { ...node, kind: 'external' }, position: saved[node.id] }))
    network.links.forEach((link, index) => elements.push({ data: { id: `edge-${index}`, source: link.sourceIp, target: link.targetIp && deviceIps.has(link.targetIp) ? link.targetIp : `external:${link.targetIp || link.targetDevice}`, label: `${shortPort(link.sourcePort)} ↔ ${shortPort(link.targetPort)}` } }))
    const hasSavedLayout = Object.keys(saved).length > 0
    if (hasSavedLayout) {
      const nodeElements = elements.filter(x => !('source' in x.data!))
      nodeElements.forEach((element, index) => {
        const id = String(element.data!.id)
        if (saved[id]) { element.position = saved[id]; return }
        const related = network.links.find(link => link.sourceIp === id || (link.targetIp && link.targetIp === id) || `external:${link.targetIp || link.targetDevice}` === id)
        const neighborId = related ? (related.sourceIp === id ? (related.targetIp && deviceIps.has(related.targetIp) ? related.targetIp : `external:${related.targetIp || related.targetDevice}`) : related.sourceIp) : ''
        const anchor = saved[neighborId]
        const angle = (index * 137.5) * Math.PI / 180
        element.position = anchor ? { x: anchor.x + Math.cos(angle) * 150, y: anchor.y + Math.sin(angle) * 150 } : { x: 180 + Math.cos(angle) * 180, y: 180 + Math.sin(angle) * 180 }
      })
    }
    const graph = cytoscape({ container: container.current, elements, minZoom: .35, maxZoom: 2.2, wheelSensitivity: .18,
      style: [
        { selector: 'node', style: { 'label': 'data(label)', 'text-wrap': 'wrap', 'text-valign': 'center', 'text-halign': 'center', 'font-size': 9, 'font-family': 'Vazirmatn', 'color': '#183039', 'background-color': '#dff5ed', 'border-color': '#0b9a70', 'border-width': 2, 'width': 82, 'height': 52, 'shape': 'round-rectangle' } },
        { selector: 'node[kind = "external"]', style: { 'background-color': '#f2f4f5', 'border-color': '#91a0a7', 'border-style': 'dashed' } },
        { selector: 'node[kind = "failed"]', style: { 'background-color': '#fff0ee', 'border-color': '#c64b3e' } },
        { selector: 'edge', style: { 'width': 1.5, 'line-color': '#78949d', 'target-arrow-color': '#78949d', 'target-arrow-shape': 'triangle', 'curve-style': 'bezier', 'label': 'data(label)', 'font-size': 7, 'font-family': 'Vazirmatn', 'text-background-color': '#ffffff', 'text-background-opacity': .92, 'text-background-padding': 3, 'color': '#435a63', 'text-rotation': 'autorotate' } }
      ] as unknown as never, layout: hasSavedLayout ? { name: 'preset', fit: true, padding: 35 } : { name: 'cose', animate: false, fit: true, padding: 35, nodeRepulsion: () => 9000, idealEdgeLength: () => 150 } })
    const savePositions = () => { const positions: Record<string, { x: number; y: number }> = { ...saved }; graph.nodes().forEach(node => { positions[node.id()] = node.position() }); localStorage.setItem(storageKey, JSON.stringify(positions)) }
    graph.on('dragfree', 'node', savePositions)
    return () => { savePositions(); graph.destroy() }
  }, [signature, storageId])
  return <div className="topology-graph" ref={container}/>
}

function shortPort(port: string) { return port.replace('GigabitEthernet', 'Gi').replace('TenGigabitEthernet', 'Te').replace('FastEthernet', 'Fa').replace('Port-channel', 'Po') }

function RevisionTimeline({ jobId, activeId, onOpen }: { jobId: string; activeId: string; onOpen: (id: string) => Promise<void> }) {
  const [revisions, setRevisions] = useState<DiscoverySummary[]>([])
  useEffect(() => { fetch(`/api/topology/discover/${jobId}/revisions`).then(response => response.ok ? response.json() : []).then(data => setRevisions(data as DiscoverySummary[])).catch(() => setRevisions([])) }, [jobId])
  return <section className="revision-timeline"><header><h3>تاریخچه بررسی‌های مجدد</h3><span>{revisions.length} اجرا</span></header><p>برای مشاهده نتیجه هر تاریخ، همان اجرا را انتخاب کنید.</p><div>{revisions.map(item => <button className={item.jobId === activeId ? 'active' : ''} key={item.jobId} onClick={() => void onOpen(item.jobId)}><span>اجرای {item.revision}</span><strong>{new Date(item.createdAt).toLocaleString('fa-IR')}</strong><i className={item.status}>{statusLabel(item.status)}</i></button>)}</div></section>
}

function HistoryModal({ items, onClose, onOpen, onRename, onDelete }: { items: DiscoverySummary[]; onClose: () => void; onOpen: (id: string) => Promise<void>; onRename: (id: string, name: string) => Promise<void>; onDelete: (id: string) => Promise<void> }) {
  const [editing, setEditing] = useState<string | null>(null)
  const [draftName, setDraftName] = useState('')
  const terminal = (status: string) => ['completed', 'failed', 'credentials_required'].includes(status)
  return <div className="modal-backdrop" onMouseDown={event => event.target === event.currentTarget && onClose()}>
    <section className="history-modal" role="dialog" aria-modal="true" aria-labelledby="history-title">
      <div className="modal-head"><div><span className="modal-icon"><History/></span><div><h2 id="history-title">تاریخچه عملیات‌ها</h2><p>روی نام عملیات کلیک کنید؛ فهرست همه اجراهای آن در صفحه نتیجه نمایش داده می‌شود.</p></div></div><button className="icon-button" aria-label="بستن" onClick={onClose}><X/></button></div>
      <div className="history-list">{items.length === 0 ? <div className="history-empty"><History/><p>هنوز عملیاتی ذخیره نشده است.</p></div> : items.map(item => <article key={item.jobId}>
        <div className="history-main">{editing === item.jobId ? <form onSubmit={async event => { event.preventDefault(); if (draftName.trim()) { await onRename(item.jobId, draftName); setEditing(null) } }}><input value={draftName} onChange={e => setDraftName(e.target.value)} maxLength={200} autoFocus/><button>ذخیره</button></form> : <button className="history-name" onClick={() => void onOpen(item.jobId)}><strong>{item.name}</strong><span>{item.ipAddress} · {new Date(item.createdAt).toLocaleString('fa-IR')}</span></button>}<span className={`history-status ${item.status}`}>{statusLabel(item.status)}</span></div>
        <div className="history-meta"><span>{item.discoveredCount} Cisco موفق</span><span>{item.failedCount} ناموفق</span><span>{item.revisionCount || 1} اجرا</span><span className="history-id">{item.operationId}</span></div>
        <div className="history-actions"><button onClick={() => { setEditing(item.jobId); setDraftName(item.name) }}><Pencil/> تغییر نام</button><button className="delete" disabled={!terminal(item.status)} title={!terminal(item.status) ? 'عملیات در حال اجرا قابل حذف نیست' : ''} onClick={() => { if (window.confirm(`عملیات «${item.name}» حذف شود؟`)) void onDelete(item.jobId) }}><Trash2/> حذف</button></div>
      </article>)}</div>
    </section>
  </div>
}

function statusLabel(status: string) { return status === 'completed' ? 'تکمیل‌شده' : status === 'failed' ? 'ناموفق' : status === 'credentials_required' ? 'نیازمند Credential' : 'در حال اجرا' }
