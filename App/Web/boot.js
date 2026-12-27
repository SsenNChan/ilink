// 主程序解析期间，先让宿主准备首屏数据。接管监听时按到达顺序交付，避免重复初始化。
(() => {
  const bridge = window.chrome.webview
  const pending = []
  const buffer = event => pending.push(event)
  bridge.addEventListener('message', buffer)
  window.attachInbox = receive => {
    bridge.removeEventListener('message', buffer)
    bridge.addEventListener('message', receive)
    delete window.attachInbox
    for (const message of pending) receive(message)
    pending.length = 0
  }
  bridge.postMessage({type:'init'})
})()
