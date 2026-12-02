mergeInto(LibraryManager.library, {
  $RoaRadioStream__deps: ['$WEBAudio'],
  $RoaRadioStream: {
    active: null,
    standby: null,
    gain: null,
    volume: 0,
    serial: 0,
    retryGesture: null,
    create: function () {
      var audio = new Audio();
      audio.crossOrigin = 'anonymous';
      audio.preload = 'auto';
      var ctx = WEBAudio.audioContext;
      if (ctx) {
        if (!this.gain) {
          this.gain = ctx.createGain();
          this.gain.gain.value = this.volume;
          this.gain.connect(ctx.destination);
        }
        ctx.createMediaElementSource(audio).connect(this.gain);
      } else {
        audio.volume = this.volume;
      }
      return audio;
    },
    clearGesture: function () {
      if (!this.retryGesture) return;
      for (var event of ['pointerup', 'touchend', 'keydown'])
        document.removeEventListener(event, this.retryGesture, true);
      this.retryGesture = null;
    },
    clear: function (audio) {
      if (!audio || !audio.hasAttribute('src')) return;
      audio.onloadedmetadata = null;
      audio.pause();
      audio.removeAttribute('src');
      audio.load();
    },
    stop: function () {
      this.serial++;
      this.clearGesture();
      this.clear(this.active);
    },
    start: function (url, offset) {
      this.stop();
      if (this.standby && this.standby.getAttribute('src') === url && !this.standby.error) {
        var previous = this.active;
        this.active = this.standby;
        this.standby = previous;
      } else {
        if (!this.active) this.active = this.create();
        this.active.src = url;
      }
      var audio = this.active, serial = this.serial, stream = this;
      var startTime = performance.now();
      var seek = function () {
        if (serial !== stream.serial || !Number.isFinite(audio.duration)) return;
        audio.currentTime = Math.min(offset + (performance.now() - startTime) / 1000,
                                     Math.max(0, audio.duration - 0.05));
      };
      audio.onloadedmetadata = seek;
      if (audio.readyState >= 1) seek();
      audio.roaPlayFailed = false;
      function play() {
        audio.play().catch(function (err) {
          if (serial !== stream.serial || err.name === 'AbortError') return;
          if (err.name !== 'NotAllowedError') { audio.roaPlayFailed = true; return; }
          if (stream.retryGesture) return;
          stream.retryGesture = function () {
            stream.clearGesture();
            if (serial !== stream.serial) return;
            if (WEBAudio.audioContext && WEBAudio.audioContext.state === 'suspended')
              WEBAudio.audioContext.resume().catch(function () {});
            seek();
            play();
          };
          for (var event of ['pointerup', 'touchend', 'keydown'])
            document.addEventListener(event, stream.retryGesture, true);
        });
      }
      play();
    }
  },
  RoaRadioPlay__deps: ['$RoaRadioStream'],
  RoaRadioPlay: function (url, offset) {
    RoaRadioStream.start(UTF8ToString(url), offset);
  },
  RoaRadioPreload__deps: ['$RoaRadioStream'],
  RoaRadioPreload: function (url) {
    var stream = RoaRadioStream;
    if (!url) { stream.clear(stream.standby); return; }
    if (!stream.standby) stream.standby = stream.create();
    stream.standby.src = UTF8ToString(url);
    stream.standby.load();
  },
  RoaRadioStatus__deps: ['$RoaRadioStream'],
  RoaRadioStatus: function () {
    var audio = RoaRadioStream.active;
    if (!audio) return 0;
    if (audio.error || audio.roaPlayFailed) return -1;
    return !audio.paused && !audio.ended && audio.readyState >= 2 ? 1 : 0;
  },
  RoaRadioSync__deps: ['$RoaRadioStream'],
  RoaRadioSync: function (offset, tolerance) {
    var audio = RoaRadioStream.active;
    if (audio && !audio.seeking && Number.isFinite(audio.duration) && Math.abs(audio.currentTime - offset) > tolerance)
      audio.currentTime = Math.min(offset, Math.max(0, audio.duration - 0.05));
  },
  RoaRadioGain__deps: ['$RoaRadioStream'],
  RoaRadioGain: function (volume) {
    var stream = RoaRadioStream;
    if (volume === stream.volume) return;
    stream.volume = volume;
    if (stream.gain) stream.gain.gain.value = volume;
    else if (stream.active) stream.active.volume = volume;
  },
  RoaRadioStop__deps: ['$RoaRadioStream'],
  RoaRadioStop: function () { RoaRadioStream.stop(); }
});
