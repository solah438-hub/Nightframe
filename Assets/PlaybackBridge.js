(() => {
  const origin = 'https://nightframe.example';
  const marker = __CHANNEL__;
  if (window === window.top) {
    if (location.origin !== origin) return;
    let active;
    window.addEventListener('message', event => {
      const data = event.data;
      if (data?.channel !== marker || !event.source || event.origin === 'null') return;
      if (data.type === 'clock') {
        if (active && active.track !== data.track && performance.now() - active.observed < 1500) return;
        active = { track: data.track, frame: event.source, origin: event.origin, observed: performance.now() };
      } else if (!['seek', 'fault', 'shortcut', 'chapters', 'activity'].includes(data.type) || data.track !== active?.track ||
                 event.source !== active.frame) return;
      chrome.webview.postMessage(data);
    });
    chrome.webview.addEventListener('message', event => {
      if (active && event.data?.track === active.track)
        active.frame.postMessage({ ...event.data, channel: marker }, active.origin);
    });
    return;
  }

  const tracks = new WeakMap();
  let active;
  let lastTime = 0;
  let lastActivity = 0;
  document.addEventListener('pointermove', () => {
    const now=performance.now();
    if (!active || now-lastActivity<300) return;
    lastActivity=now;
    top.postMessage({ type:'activity', channel:marker, track:active.id }, origin);
  }, true);
  let temporary;
  function readChapters(track) {
    if (performance.now() - (track.lastChapterCheck || 0) < 650) return;
    track.lastChapterCheck = performance.now();
    const chapterTracks = [...track.video.textTracks].filter(textTrack => textTrack.kind === 'chapters');
    for (const textTrack of chapterTracks) if (textTrack.mode === 'disabled') textTrack.mode = 'hidden';
    const cues = [...(chapterTracks.find(textTrack => textTrack.cues?.length)?.cues || [])].slice(0,150);
    track.thumbnails ||= new Map();
    const position = track.video.currentTime;
    const cue = cues.find(item => position >= item.startTime && position - item.startTime < 2);
    if (cue && track.thumbnails.size < 24 && !track.thumbnails.has(cue.startTime) && track.video.readyState >= 2 && !track.video.seeking) {
      try {
        const canvas = document.createElement('canvas');
        canvas.width = 144; canvas.height = 81;
        canvas.getContext('2d').drawImage(track.video, 0, 0, 144, 81);
        const image = canvas.toDataURL('image/jpeg', .62);
        track.thumbnails.set(cue.startTime, image.length < 18000 ? image : null);
      } catch { track.thumbnails.set(cue.startTime, null); }
    }
    const chapters = cues.map(item => ({
      start:item.startTime, end:item.endTime,
      title:String(item.text || '').replace(/<[^>]*>/g,'').trim().slice(0,140),
      thumbnail:track.thumbnails.get(item.startTime)
    })).filter(item => item.title && item.end > item.start);
    const signature = JSON.stringify(chapters);
    if (chapters.length && signature !== track.chapterSignature) {
      track.chapterSignature = signature;
      top.postMessage({type:'chapters', channel:marker, track:track.id, chapters}, origin);
    }
  }
  document.addEventListener('error', event => {
    if (event.target === active?.video)
      top.postMessage({ type: 'fault', channel: marker, track: active.id }, origin);
  }, true);
  document.addEventListener('keydown', event => {
    if (!active || event.altKey || event.ctrlKey || event.metaKey || event.repeat ||
        event.target?.closest?.('input, textarea, select, button, [contenteditable]')) return;
    if (![' ', 'ArrowLeft', 'ArrowRight', 'f', 'm', 'c', 'r'].includes(event.key)) return;
    event.preventDefault();
    event.stopImmediatePropagation();
    top.postMessage({type: 'shortcut', channel: marker, track: active.id, shortcut: event.key}, origin);
  }, true);
  function getTrack(video) {
    let track = tracks.get(video);
    if (track?.src === video.currentSrc) return track;
    track = { id: crypto.randomUUID(), src: video.currentSrc, video, identity: null };
    // A player session or manifest URL does not identify a fixed edition.
    try {
      const asset = new URL(track.src);
      if (asset.protocol === 'https:' && /\.(mp4|webm|m4v)$/i.test(asset.pathname)) {
        crypto.subtle.digest('SHA-256', new TextEncoder().encode(asset.href)).then(bytes => {
          track.identity = [...new Uint8Array(bytes)].map(byte => byte.toString(16).padStart(2,'0')).join('');
        }).catch(() => {});
      }
    } catch {}
    tracks.set(video, track);
    video.addEventListener('emptied', () => tracks.delete(video), { once: true });
    return track;
  }

  setInterval(() => {
    const videos = [...document.querySelectorAll('video')].filter(video =>
      video.duration > 120 && Number.isFinite(video.duration));
    const video = videos.find(candidate => candidate === active?.video) || videos[0];
    if (!video) return;
    const track = getTrack(video);
    const advancing = track === active && !video.paused && !video.seeking && video.currentTime > lastTime + .03;
    active = track;
    lastTime = video.currentTime;
    top.postMessage({
      type: 'clock', channel: marker, track: track.id, duration: video.duration,
      position: lastTime, advancing, identity: track.identity, paused: video.paused,
      ended: video.ended, waiting: !video.paused && !video.seeking && video.readyState < 3,
      failed: !!video.error, seeking: video.seeking, width:video.videoWidth, height:video.videoHeight,
      captionAvailable:[...video.textTracks].some(item=>item.kind==='captions'||item.kind==='subtitles'),
      temporaryCaptions:!!temporary && temporary.video===video && temporary.track.mode==='showing'
    }, origin);
    if (temporary && video === temporary.video && video.currentTime < temporary.until - .25) temporary.armed = true;
    if (temporary && (temporary.video !== video || temporary.armed && !video.seeking && video.currentTime >= temporary.until ||
                      !temporary.armed && performance.now() - temporary.requested > 2500)) {
      if (temporary.track.mode === 'showing') temporary.track.mode = temporary.mode;
      temporary = null;
    }
    readChapters(track);
  }, 300);

  window.addEventListener('message', event => {
    const data = event.data;
    if (event.source !== top || event.origin !== origin || data?.channel !== marker ||
        !active || data.track !== active.id) return;
    const { video } = active;
    if (getTrack(video) !== active || !video.isConnected) return;
    if (data.type === 'temporaryCaptions' && Number.isFinite(data.until)) {
      const captions = [...video.textTracks].filter(item => item.kind === 'captions' || item.kind === 'subtitles');
      if (temporary?.video === video) temporary.until = data.until;
      else if (captions.length && !captions.some(item => item.mode === 'showing')) {
        temporary = {video, track:captions[0], mode:captions[0].mode, until:data.until, requested:performance.now(), armed:false};
        temporary.track.mode = 'showing';
      }
      return;
    }
    if (data.type === 'toggle') {
      if (video.paused) video.play().catch(() => {});
      else video.pause();
      return;
    }
    if (data.type !== 'seek' ||
        Math.abs(data.duration - video.duration) > .25 ||
        (data.identity && data.identity !== active.identity) ||
        !Number.isFinite(data.start) || !Number.isFinite(data.end) ||
        (!data.relative && (video.currentTime < data.start - .5 || video.currentTime >= data.end)) ||
        data.end > video.duration + .01) return;
    const position = video.currentTime;
    const request = data.request;
    const track = active.id;
    const target = Math.min(data.end, video.duration);
    const report = () => top.postMessage({
      type: 'seek', channel: marker, track, request, before: position,
      position: video.currentTime, success: Math.abs(video.currentTime - target) <= 1
    }, origin);
    try {
      video.addEventListener('seeked', report, { once: true });
      video.currentTime = target;
      if (!video.seeking) {
        video.removeEventListener('seeked', report);
        report();
      }
    } catch {
      video.removeEventListener('seeked', report);
      report();
    }
  });
})();
