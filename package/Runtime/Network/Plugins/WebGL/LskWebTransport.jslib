// WebTransport datagrams for WebTransportTransport (NetworkTransport.cs).
// Session states: 0 connecting, 1 open, 2 closed or failed.
var LskWebTransportLibrary = {
    $LskWebTransport: {
        next: 1,
        sessions: {},
        // Datagrams the game has not collected yet. More than this and the game is not running;
        // the newest are dropped, as the network might have done anyway.
        maxQueued: 256,
    },

    LskWebTransport_Open: function (urlPointer, hashPointer) {
        var url = UTF8ToString(urlPointer);
        var hash = UTF8ToString(hashPointer);
        var id = LskWebTransport.next++;
        var session = { state: 0, queue: [], writer: null, transport: null };
        LskWebTransport.sessions[id] = session;

        if (typeof WebTransport === 'undefined') {
            console.error('This browser has no WebTransport.');
            session.state = 2;
            return id;
        }
        var options = {};
        if (hash.length === 64) {
            // A self-signed development certificate: the browser accepts it by its hash.
            var bytes = new Uint8Array(32);
            for (var i = 0; i < 32; i++) bytes[i] = parseInt(hash.substr(i * 2, 2), 16);
            options.serverCertificateHashes = [{ algorithm: 'sha-256', value: bytes.buffer }];
        }
        var transport;
        try {
            transport = new WebTransport(url, options);
        } catch (error) {
            console.error('WebTransport to ' + url + ' failed: ' + error);
            session.state = 2;
            return id;
        }
        session.transport = transport;
        var fail = function (error) {
            if (session.state !== 2 && error) console.warn('WebTransport to ' + url + ' closed: ' + error);
            session.state = 2;
        };
        transport.ready.then(function () {
            if (session.state === 2) return;
            var datagrams = transport.datagrams;
            var writable = datagrams.createWritable ? datagrams.createWritable() : datagrams.writable;
            session.writer = writable.getWriter();
            session.state = 1;
            var reader = datagrams.readable.getReader();
            var pump = function () {
                reader.read().then(function (result) {
                    if (result.done) {
                        fail();
                        return;
                    }
                    if (session.queue.length < LskWebTransport.maxQueued) session.queue.push(result.value);
                    pump();
                }, fail);
            };
            pump();
        }, fail);
        transport.closed.then(function () { fail(); }, fail);
        return id;
    },

    LskWebTransport_State: function (id) {
        var session = LskWebTransport.sessions[id];
        return session ? session.state : 2;
    },

    LskWebTransport_Send: function (id, pointer, length) {
        var session = LskWebTransport.sessions[id];
        if (!session || session.state !== 1) return;
        // Copy: the write happens later, when this part of the heap holds something else.
        session.writer.write(HEAPU8.slice(pointer, pointer + length)).catch(function () {});
    },

    LskWebTransport_Receive: function (id, pointer, capacity) {
        var session = LskWebTransport.sessions[id];
        if (!session) return 0;
        while (session.queue.length > 0) {
            var datagram = session.queue.shift();
            if (datagram.length > capacity) continue;
            HEAPU8.set(datagram, pointer);
            return datagram.length;
        }
        return 0;
    },

    LskWebTransport_Close: function (id) {
        var session = LskWebTransport.sessions[id];
        if (!session) return;
        session.state = 2;
        delete LskWebTransport.sessions[id];
        try {
            if (session.transport) session.transport.close();
        } catch (error) {
            // Already closed.
        }
    },
};

autoAddDeps(LskWebTransportLibrary, '$LskWebTransport');
mergeInto(LibraryManager.library, LskWebTransportLibrary);
