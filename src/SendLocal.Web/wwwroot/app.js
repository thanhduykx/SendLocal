'use strict';

const POLL_MS = 2500;
const $ = id => document.getElementById(id);

// ---- SHA-256 ----
// Browsers only offer crypto.subtle on HTTPS pages, and this page is plain HTTP on the local network.

const K = new Uint32Array([
  0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
  0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
  0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
  0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
  0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
  0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
  0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
  0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2]);

function sha256(bytes) {
  const h = new Uint32Array([
    0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]);
  const w = new Uint32Array(64);

  const compress = (data, start) => {
    for (let i = 0, p = start; i < 16; i++, p += 4)
      w[i] = data[p] << 24 | data[p + 1] << 16 | data[p + 2] << 8 | data[p + 3];
    for (let i = 16; i < 64; i++) {
      const x = w[i - 15], y = w[i - 2];
      const s0 = (x >>> 7 | x << 25) ^ (x >>> 18 | x << 14) ^ x >>> 3;
      const s1 = (y >>> 17 | y << 15) ^ (y >>> 19 | y << 13) ^ y >>> 10;
      w[i] = w[i - 16] + s0 + w[i - 7] + s1;
    }
    let a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], j = h[7];
    for (let i = 0; i < 64; i++) {
      const s1 = (e >>> 6 | e << 26) ^ (e >>> 11 | e << 21) ^ (e >>> 25 | e << 7);
      const t1 = j + s1 + (e & f ^ ~e & g) + K[i] + w[i] | 0;
      const s0 = (a >>> 2 | a << 30) ^ (a >>> 13 | a << 19) ^ (a >>> 22 | a << 10);
      const t2 = s0 + (a & b ^ a & c ^ b & c) | 0;
      j = g; g = f; f = e; e = d + t1 | 0;
      d = c; c = b; b = a; a = t1 + t2 | 0;
    }
    h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += j;
  };

  const whole = bytes.length - bytes.length % 64;
  for (let p = 0; p < whole; p += 64) compress(bytes, p);

  const tail = new Uint8Array(bytes.length % 64 < 56 ? 64 : 128);
  tail.set(bytes.subarray(whole));
  tail[bytes.length - whole] = 0x80;
  const view = new DataView(tail.buffer);
  view.setUint32(tail.length - 8, Math.floor(bytes.length / 0x20000000));
  view.setUint32(tail.length - 4, bytes.length << 3);
  for (let p = 0; p < tail.length; p += 64) compress(tail, p);

  return Array.from(h, n => n.toString(16).padStart(8, '0')).join('');
}

// ---- Small helpers ----

const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

function formatSize(bytes) {
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  while (bytes >= 1024 && unit < units.length - 1) { bytes /= 1024; unit++; }
  return `${unit === 0 ? bytes : bytes.toFixed(1)} ${units[unit]}`;
}

function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
}

// ---- Phone -> PC ----

const PREVIEW_COUNT = 4;
const PREVIEW_PIXELS = 320;

function once(target, event) {
  return new Promise((resolve, reject) => {
    target.addEventListener(event, resolve, { once: true });
    target.addEventListener('error', () => reject(new Error(event)), { once: true });
  });
}

function drawPreview(source, width, height) {
  const scale = Math.min(1, PREVIEW_PIXELS / Math.max(width, height));
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(1, Math.round(width * scale));
  canvas.height = Math.max(1, Math.round(height * scale));
  const context = canvas.getContext('2d');
  context.fillStyle = '#fff'; // JPEG has no transparency.
  context.fillRect(0, 0, canvas.width, canvas.height);
  context.drawImage(source, 0, 0, canvas.width, canvas.height);
  return canvas.toDataURL('image/jpeg', 0.75).split(',')[1];
}

async function previewImage(file) {
  const bitmap = await createImageBitmap(file);
  try { return drawPreview(bitmap, bitmap.width, bitmap.height); } finally { bitmap.close(); }
}

async function previewVideo(file) {
  const video = document.createElement('video');
  const url = URL.createObjectURL(file);
  try {
    video.muted = true;
    video.playsInline = true;
    video.preload = 'auto';
    video.src = url;
    await once(video, 'loadeddata');
    video.currentTime = Math.min(1, video.duration / 2 || 0);
    await once(video, 'seeked');
    return drawPreview(video, video.videoWidth, video.videoHeight);
  } finally {
    video.removeAttribute('src');
    URL.revokeObjectURL(url);
  }
}

/** Small pictures for the PC's question. Files the browser cannot show simply have none. */
async function makePreviews(files) {
  const previews = [];
  for (const file of files.filter(f => /^(image|video)[/]/.test(f.type)).slice(0, PREVIEW_COUNT)) {
    try {
      const preview = await Promise.race([
        file.type.startsWith('image/') ? previewImage(file) : previewVideo(file),
        wait(4000)]);
      if (preview) previews.push(preview);
    } catch { /* unsupported format */ }
  }
  return previews;
}

class UnreadableFile extends Error {}

async function readChunk(file, offset, size) {
  let bytes;
  try {
    bytes = new Uint8Array(await file.slice(offset, offset + size).arrayBuffer());
  } catch {
    throw new UnreadableFile();
  }
  return { bytes, hash: sha256(bytes) };
}

/** Sends one batch. The server's answer always says which file and offset it needs next, so any failure can resume. */
class Upload {
  constructor(files) {
    this.files = files;
    this.total = files.reduce((sum, file) => sum + file.size, 0);
    this.before = files.map((sum => file => (sum += file.size) - file.size)(0));
    this.id = null;
    this.cancelled = false;
    this.render();
  }

  render() {
    this.card = element('li');
    const row = element('div', 'row');
    const text = element('div', 'grow');
    const title = this.files.length === 1 ? this.files[0].name : `${this.files.length} file`;
    text.append(element('div', 'name', `${title} · ${formatSize(this.total)}`));
    this.bar = element('progress');
    this.bar.max = 1;
    this.bar.value = 0;
    this.bar.setAttribute('aria-label', 'Tiến độ gửi');
    this.status = element('div', 'muted', 'Đang chờ đến lượt…');
    text.append(this.bar, this.status);
    this.stop = element('button', 'button small', 'Hủy');
    this.stop.onclick = () => this.cancel();
    row.append(text, this.stop);
    this.card.append(row);
    $('uploads').prepend(this.card);
  }

  finish(message, ok) {
    this.finished = true;
    this.bar.remove();
    this.stop.remove();
    this.status.textContent = message;
    this.status.className = ok ? 'good' : 'bad';
  }

  cancel() {
    this.cancelled = true;
    if (this.id) navigator.sendBeacon(`api/uploads/${this.id}/cancel`);
    this.finish('Đã hủy.', false);
  }

  async run() {
    if (this.cancelled) return;
    try {
      await this.transfer();
    } catch (error) {
      if (this.cancelled) return;
      if (this.id) navigator.sendBeacon(`api/uploads/${this.id}/cancel`);
      this.finish(error.message, false);
    }
  }

  async transfer() {
    this.status.textContent = 'Đang chuẩn bị…';
    const previews = await makePreviews(this.files);
    if (this.cancelled) return;
    const answer = await this.request('api/uploads', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ files: this.files.map(f => ({ name: f.name, size: f.size, modified: f.lastModified })), previews }),
    });
    const begun = await answer.json();
    if (!answer.ok) throw new Error(begun.error);
    this.id = begun.id;
    if (this.cancelled) { navigator.sendBeacon(`api/uploads/${this.id}/cancel`); return; }

    let state = await this.waitForApproval();
    this.started = performance.now();
    let ready = null;
    let skipped = 0;
    let rejected = 0;
    while (!state.done) {
      if (this.cancelled) return;
      const { index, offset } = state;
      const file = this.files[index];
      const chunk = ready?.index === index && ready.offset === offset
        ? ready.chunk : readChunk(file, offset, begun.chunkSize);
      ready = null;
      this.show(index, offset);

      let response;
      try {
        const { bytes, hash } = await chunk;
        // Read and hash the following chunk while this one is on the wire.
        ready = this.prepareAfter(index, offset + bytes.length, begun.chunkSize);
        response = await this.request(`api/uploads/${this.id}/${index}/${offset}`,
          { method: 'PUT', headers: { 'X-Sha256': hash, 'Content-Type': 'application/octet-stream' }, body: bytes });
      } catch (error) {
        if (!(error instanceof UnreadableFile)) throw error;
        skipped++;
        response = await this.request(`api/uploads/${this.id}/skip/${index}`, { method: 'POST' });
      }

      if (response.status === 404) throw new Error('Máy tính không còn giữ lượt gửi này. Hãy gửi lại.');
      if (response.status === 400) { await wait(500); continue; } // The body was cut off on the way: send it again.
      const next = await response.json();
      if (next.error && !next.done && response.status === 410) throw new Error(next.error);
      if (skipped > 0 && next.index >= this.files.length)
        throw new Error(`${skipped} file không đọc được trên điện thoại, ${this.files.length - skipped} file đã gửi đủ.`);
      rejected = response.status === 422 ? rejected + 1 : 0;
      if (rejected > 5) throw new Error(`Không gửi được ${file.name}: file đã thay đổi hoặc đường truyền bị lỗi.`);
      state = next;
    }
    this.finish('Đã gửi xong, dữ liệu khớp SHA-256.', true);
  }

  /** The person at the PC decides; nothing is sent before that. */
  async waitForApproval() {
    for (;;) {
      this.status.textContent = 'Đang chờ bấm “Nhận” trên máy tính…';
      const response = await this.request(`api/uploads/${this.id}`);
      if (!response.ok) throw new Error('Máy tính không còn giữ lượt gửi này. Hãy gửi lại.');
      const state = await response.json();
      if (state.error) throw new Error(state.error);
      if (!state.waiting) return state;
      await wait(1000);
    }
  }

  prepareAfter(index, offset, size) {
    if (offset >= this.files[index].size) { index++; offset = 0; }
    if (index >= this.files.length) return null;
    const chunk = readChunk(this.files[index], offset, size);
    chunk.catch(() => {}); // Reported when its turn comes.
    return { index, offset, chunk };
  }

  /** Retries for as long as the PC is unreachable: locking the screen or losing Wi-Fi must not lose the batch. */
  async request(url, options) {
    for (let attempt = 1; ; attempt++) {
      if (this.cancelled) throw new Error('Đã hủy.');
      try {
        return await fetch(url, options);
      } catch {
        this.status.textContent = 'Mất kết nối, đang thử lại…';
        await wait(Math.min(attempt, 5) * 1000);
      }
    }
  }

  show(index, offset) {
    const sent = this.before[index] + offset;
    const seconds = (performance.now() - this.started) / 1000;
    this.bar.value = this.total ? sent / this.total : 0;
    const count = this.files.length > 1 ? `File ${index + 1}/${this.files.length} · ` : '';
    const speed = seconds > 1 ? ` · ${formatSize(sent / seconds)}/s` : '';
    this.status.textContent = `${count}${formatSize(sent)} / ${formatSize(this.total)}${speed}`;
  }
}

const uploads = [];
let queue = Promise.resolve();

$('picker').addEventListener('change', event => {
  const files = [...event.target.files];
  event.target.value = ''; // Lets the same file be picked again.
  if (files.length === 0) return;
  const upload = new Upload(files);
  uploads.push(upload);
  queue = queue.then(() => upload.run());
});

const isSending = () => uploads.some(u => !u.finished);
window.addEventListener('beforeunload', event => { if (isSending()) event.preventDefault(); });
window.addEventListener('pagehide', () => {
  for (const upload of uploads) if (!upload.finished && upload.id) navigator.sendBeacon(`api/uploads/${upload.id}/cancel`);
});

// ---- PC -> phone ----

let shown = '';

function renderShares(shares) {
  const version = JSON.stringify(shares);
  if (version === shown) return; // Rebuilding would make buttons jump under the user's finger.
  shown = version;
  $('empty').hidden = shares.length > 0;
  $('shares').replaceChildren(...shares.map(share => {
    const box = element('div', 'share');
    if (share.files.length > 1) {
      const all = element('a', 'button primary', `Tải tất cả ${share.files.length} file (.zip)`);
      all.href = `files/${share.id}/all.zip`;
      box.append(all);
    }
    const list = element('ul');
    for (const file of share.files) {
      const item = element('li', 'row');
      const text = element('div', 'grow');
      text.append(element('div', 'name', file.name), element('div', 'muted', formatSize(file.size)));
      const link = element('a', 'button small', 'Tải về');
      link.href = `files/${share.id}/${file.id}`;
      link.setAttribute('aria-label', `Tải về ${file.name}`);
      item.append(text, link);
      list.append(item);
    }
    box.append(list);
    return box;
  }));
}

async function poll() {
  try {
    const response = await fetch('api/shares');
    if (!response.ok) throw new Error();
    const state = await response.json();
    $('device').textContent = `Đã kết nối với ${state.device}`;
    $('device').className = 'good';
    renderShares(state.shares);
  } catch {
    $('device').textContent = 'Không thấy máy tính. Kiểm tra Wi-Fi, hoặc quét lại mã QR nếu đã mở lại SendLocal.';
    $('device').className = 'bad';
  }
  setTimeout(poll, POLL_MS);
}

// ---- Getting the untouched original out of the phone ----

const isApple = /iPhone|iPad|iPod/.test(navigator.userAgent);
$('hint').textContent = isApple
  ? 'Để giữ ảnh HEIC gốc: trong khung chọn ảnh, bấm Tùy chọn và chọn “Hiện tại”, đừng để “Tự động”. Giữ màn hình sáng khi đang gửi.'
  : 'Để giữ ảnh gốc kèm vị trí GPS: chọn từ ứng dụng Files (Tệp) thay vì khung chọn ảnh. Giữ màn hình sáng khi đang gửi.';
$('shortcut').textContent = (isApple
  ? 'Bấm nút Chia sẻ rồi chọn “Thêm vào MH chính”.'
  : 'Bấm ⋮ ở góc Chrome rồi chọn “Thêm vào màn hình chính”.')
  + ' Lần sau chỉ cần chạm biểu tượng đó khi SendLocal đang mở trên máy tính.';

poll();
