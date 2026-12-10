/**
 * Where the server is: the folder the page was loaded from, without a trailing slash, so the game also works when it is
 * served under a sub-path (/turing/api/..., not /api/...).
 */
export function serverBase() {
    return new URL('.', document.baseURI).href.replace(/\/+$/, '');
}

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
 * A small JSON client over `fetch`: a base URL, default headers and a timeout. A failed call (no network, a timeout or
 * an HTTP error) rejects with a NetworkError that carries the server's own error message when it sent one.
 */
export class NetworkManager {
    constructor({baseUrl = '', timeout = 10000, headers = {}} = {}) {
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

            return data;
        } finally {
            clearTimeout(timer);
            signal?.removeEventListener('abort', onAbort);
        }
    }

    get(path, opts) { return this.request('GET', path, opts); }
    post(path, body, opts) { return this.request('POST', path, {...opts, body}); }
    put(path, body, opts) { return this.request('PUT', path, {...opts, body}); }
    delete(path, opts) { return this.request('DELETE', path, opts); }
}
