import Phaser from 'phaser';

export const NetworkEvents = {
    REQUEST: 'request',   // (req)
    RESPONSE: 'response', // (res)  res = {method, path, status, data}
    ERROR: 'error',       // (err)  NetworkError
};

export class NetworkError extends Error {
    constructor(message, {status = 0, data = null, method, path, cause} = {}) {
        super(message, {cause});
        this.name = 'NetworkError';
        this.status = status;
        this.data = data;
        this.method = method;
        this.path = path;
    }
}

/**
 * HTTP network manager built on Phaser's event emitter.
 *
 * Every call both returns a promise AND emits events, so scenes can either
 * `await net.post(...)` or subscribe with `net.on('response', ...)`.
 */
export class NetworkManager extends Phaser.Events.EventEmitter {
    constructor({baseUrl = '', timeout = 10000, headers = {}} = {}) {
        super();
        this.baseUrl = baseUrl.replace(/\/+$/, '');
        this.timeout = timeout;
        this.headers = {'Content-Type': 'application/json', ...headers};
    }

    setHeader(name, value) {
        if (value == null) delete this.headers[name];
        else this.headers[name] = value;
    }

    async request(method, path, {body, headers, timeout = this.timeout, signal} = {}) {
        method = method.toUpperCase();
        const url = this.baseUrl + path;
        const controller = new AbortController();
        const onAbort = () => controller.abort();
        signal?.addEventListener('abort', onAbort);
        const timer = setTimeout(() => controller.abort(), timeout);

        this.emit(NetworkEvents.REQUEST, {method, path, body});

        try {
            let res;
            try {
                res = await fetch(url, {
                    method,
                    headers: {...this.headers, ...headers},
                    body: body === undefined ? undefined : JSON.stringify(body),
                    signal: controller.signal,
                });
            } catch (cause) {
                const timedOut = controller.signal.aborted && !signal?.aborted;
                throw new NetworkError(timedOut ? 'Request timed out' : 'Network request failed', {
                    method, path, cause,
                });
            }

            const text = await res.text();
            let data = null;
            if (text) {
                try { data = JSON.parse(text); } catch { data = text; }
            }

            if (!res.ok) {
                throw new NetworkError(data?.error ?? data?.message ?? `HTTP ${res.status}`, {
                    status: res.status, data, method, path,
                });
            }

            this.emit(NetworkEvents.RESPONSE, {method, path, status: res.status, data});
            return data;
        } catch (err) {
            this.emit(NetworkEvents.ERROR, err);
            throw err;
        } finally {
            clearTimeout(timer);
            signal?.removeEventListener('abort', onAbort);
        }
    }

    get(path, opts) { return this.request('GET', path, opts); }
    post(path, body, opts) { return this.request('POST', path, {...opts, body}); }
    put(path, body, opts) { return this.request('PUT', path, {...opts, body}); }
    delete(path, opts) { return this.request('DELETE', path, opts); }

    destroy() {
        this.removeAllListeners();
    }
}
