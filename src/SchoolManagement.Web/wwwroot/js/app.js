// Small browser helpers called from Blazor (Services/BrowserFiles.cs).
window.smFiles = {
    // Saves bytes the API returned (exports, documents) as a download.
    download: function (fileName, contentType, base64) {
        const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
        const url = URL.createObjectURL(new Blob([bytes], { type: contentType }));
        const a = document.createElement('a');
        a.href = url;
        a.download = fileName;
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(() => URL.revokeObjectURL(url), 10000);
    },
    // Opens bytes in a new tab (printable HTML pages, photos, PDFs). Falls back to a download when the
    // browser blocks the pop-up (the click's user activation can expire while the file is fetched).
    open: function (contentType, base64, fileName) {
        const bytes = Uint8Array.from(atob(base64), c => c.charCodeAt(0));
        const url = URL.createObjectURL(new Blob([bytes], { type: contentType }));
        const win = window.open(url, '_blank');
        if (!win) {
            const a = document.createElement('a');
            a.href = url;
            a.download = fileName || 'download';
            document.body.appendChild(a);
            a.click();
            a.remove();
        }
        setTimeout(() => URL.revokeObjectURL(url), 60000);
    }
};

// Device location for the staff mobile punch (ATT-06) and bus driver mode (TRN-04). get() resolves to null when denied.
window.smGeo = {
    get: function () {
        return new Promise(resolve => {
            if (!navigator.geolocation) { resolve(null); return; }
            navigator.geolocation.getCurrentPosition(
                p => resolve({ latitude: p.coords.latitude, longitude: p.coords.longitude, accuracy: p.coords.accuracy }),
                () => resolve(null),
                { enableHighAccuracy: true, timeout: 10000, maximumAge: 60000 });
        });
    },
    // Calls dotnet.OnPosition(lat, lng, speedKmh, heading, accuracy) on every fix, or dotnet.OnGeoError(message). Returns a watch id.
    watch: function (dotnet) {
        if (!navigator.geolocation) { dotnet.invokeMethodAsync('OnGeoError', 'This device has no location service.'); return -1; }
        return navigator.geolocation.watchPosition(
            p => dotnet.invokeMethodAsync('OnPosition', p.coords.latitude, p.coords.longitude,
                p.coords.speed == null ? null : p.coords.speed * 3.6, p.coords.heading, p.coords.accuracy),
            e => dotnet.invokeMethodAsync('OnGeoError', e.message || 'Location is not available.'),
            { enableHighAccuracy: true, maximumAge: 5000, timeout: 20000 });
    },
    clear: function (id) { if (id >= 0 && navigator.geolocation) navigator.geolocation.clearWatch(id); },
    // Keeps the driver's phone screen on while sharing the location (where the browser supports it).
    wakeLock: null,
    keepAwake: async function (on) {
        try {
            if (on && 'wakeLock' in navigator) this.wakeLock = await navigator.wakeLock.request('screen');
            else if (!on && this.wakeLock) { await this.wakeLock.release(); this.wakeLock = null; }
        } catch (e) { /* not supported: the driver keeps the screen on */ }
    }
};

// Live bus map (TRN-04) on Leaflet + OpenStreetMap tiles. One map per element id; update() redraws buses, routes and stops.
window.smMap = {
    maps: {},
    create: function (id) {
        if (!window.L || !document.getElementById(id)) return false;
        if (this.maps[id]) this.dispose(id);
        const map = L.map(id, { zoomControl: true }).setView([23.7808, 90.4093], 12); // Dhaka
        L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
            maxZoom: 19, attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors'
        }).addTo(map);
        const entry = { map: map, layer: L.layerGroup().addTo(map), fitted: false, bounds: null };
        this.maps[id] = entry;
        // Tabs and dialogs size the map after it is created: redraw the tiles and fit the view once it has a real size.
        if (window.ResizeObserver) {
            entry.observer = new ResizeObserver(() => {
                map.invalidateSize();
                if (!entry.fitted && entry.bounds && map.getSize().x > 0) { map.fitBounds(entry.bounds, { padding: [40, 40], maxZoom: 15 }); entry.fitted = true; }
            });
            entry.observer.observe(document.getElementById(id));
        }
        setTimeout(() => map.invalidateSize(), 200);
        return true;
    },
    esc: function (s) { const d = document.createElement('div'); d.textContent = s == null ? '' : String(s); return d.innerHTML; },
    // data: { vehicles: [{id,name,reg,lat,lng,online,seen,speed,heading,next,eta,onBoard,route:[[lat,lng]],stops:[{name,lat,lng,passed,time}],trail:[[lat,lng]],highlight}], myStop: {name,lat,lng}, follow }
    update: function (id, data) {
        const m = this.maps[id];
        if (!m) return;
        m.layer.clearLayers();
        const bounds = [];
        for (const v of data.vehicles || []) {
            if (v.route && v.route.length > 1)
                L.polyline(v.route, { color: v.highlight ? '#1d6fb8' : '#64748b', weight: v.highlight ? 5 : 3, opacity: 0.55, dashArray: '6 6' }).addTo(m.layer);
            for (const s of v.stops || []) {
                if (s.lat == null) continue;
                L.circleMarker([s.lat, s.lng], { radius: 6, color: s.passed ? '#94a3b8' : '#0b3d6e', fillColor: s.passed ? '#cbd5e1' : '#ffffff', fillOpacity: 1, weight: 2 })
                    .bindTooltip(this.esc(s.name) + (s.time ? ' · ' + this.esc(s.time) : '') + (s.passed ? ' (passed)' : '')).addTo(m.layer);
                bounds.push([s.lat, s.lng]);
            }
            if (v.trail && v.trail.length > 1) L.polyline(v.trail, { color: '#16a34a', weight: 4, opacity: 0.8 }).addTo(m.layer);
            if (v.lat == null) continue;
            const icon = L.divIcon({
                className: '', iconSize: [40, 40], iconAnchor: [20, 20],
                html: '<div class="sm-bus ' + (v.online ? 'on' : 'off') + (v.highlight ? ' hl' : '') + '" style="--rot:' + (Number(v.heading) || 0) + 'deg">' +
                      '<span class="sm-bus-arrow"></span><span class="sm-bus-ico">🚌</span><span class="sm-bus-label">' + this.esc(v.name) + '</span></div>'
            });
            const info = '<b>' + this.esc(v.name) + '</b> ' + this.esc(v.reg) + '<br>' +
                (v.online ? (v.speed != null ? Math.round(v.speed) + ' km/h' : 'moving') : 'offline · last seen ' + this.esc(v.seen || '')) +
                (v.next ? '<br>Next: ' + this.esc(v.next) + (v.eta != null ? ' · ~' + v.eta + ' min' : '') : '') +
                (v.onBoard ? '<br>On board: ' + v.onBoard : '');
            L.marker([v.lat, v.lng], { icon: icon, zIndexOffset: v.highlight ? 1000 : 0 }).bindPopup(info).addTo(m.layer);
            bounds.push([v.lat, v.lng]);
        }
        if (data.myStop && data.myStop.lat != null) {
            L.circleMarker([data.myStop.lat, data.myStop.lng], { radius: 10, color: '#dc2626', fillColor: '#fecaca', fillOpacity: 1, weight: 3 })
                .bindTooltip(this.esc(data.myStop.label || 'Your stop') + ': ' + this.esc(data.myStop.name), { permanent: true, direction: 'top' }).addTo(m.layer);
            bounds.push([data.myStop.lat, data.myStop.lng]);
        }
        const followed = (data.vehicles || []).find(v => v.highlight && v.lat != null);
        if (data.follow && followed) m.map.panTo([followed.lat, followed.lng]);
        else if (!m.fitted && bounds.length) {
            m.bounds = bounds;
            if (m.map.getSize().x > 0 && m.map.getSize().y > 0) { m.map.invalidateSize(); m.map.fitBounds(bounds, { padding: [40, 40], maxZoom: 15 }); m.fitted = true; }
        }
    },
    // Route editor: a click on the map calls dotnet.OnMapClick(lat, lng).
    onClick: function (id, dotnet) {
        const m = this.maps[id];
        if (!m) return;
        m.map.off('click');
        m.map.on('click', e => dotnet.invokeMethodAsync('OnMapClick', e.latlng.lat, e.latlng.lng));
        m.map.getContainer().style.cursor = 'crosshair';
    },
    focus: function (id, lat, lng) { const m = this.maps[id]; if (m && lat != null) m.map.setView([lat, lng], 16); },
    refit: function (id) { const m = this.maps[id]; if (m) m.fitted = false; },
    dispose: function (id) { const m = this.maps[id]; if (m) { if (m.observer) m.observer.disconnect(); m.map.remove(); delete this.maps[id]; } }
};
