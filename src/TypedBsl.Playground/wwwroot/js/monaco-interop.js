window.typedbslMonaco = {
    _editors: {},

    createEditor: async function (containerId, options) {
        await window.monacoLoaderPromise;
        const container = document.getElementById(containerId);
        if (!container) throw new Error(`Container ${containerId} not found`);

        const editor = monaco.editor.create(container, {
            value: options.value || '',
            language: options.language || 'plaintext',
            theme: 'vs-dark',
            readOnly: !!options.readOnly,
            automaticLayout: true,
            minimap: { enabled: false },
            fontSize: 14,
            scrollBeyondLastLine: false,
            renderWhitespace: 'selection'
        });
        this._editors[containerId] = editor;
        return true;
    },

    getValue: function (containerId) {
        const editor = this._editors[containerId];
        return editor ? editor.getValue() : '';
    },

    setValue: function (containerId, value) {
        const editor = this._editors[containerId];
        if (editor && editor.getValue() !== value) {
            editor.setValue(value);
        }
    },

    setMarkers: function (containerId, markers) {
        const editor = this._editors[containerId];
        if (!editor) return;

        const model = editor.getModel();
        const monacoMarkers = (markers || []).map(m => ({
            severity: m.severity === 'Error'
                ? monaco.MarkerSeverity.Error
                : m.severity === 'Warning'
                    ? monaco.MarkerSeverity.Warning
                    : monaco.MarkerSeverity.Info,
            message: m.message,
            code: m.code || undefined,
            startLineNumber: m.line,
            startColumn: m.column,
            endLineNumber: m.endLine || m.line,
            endColumn: m.endColumn && m.endColumn > m.column
                ? m.endColumn
                : m.column + 1
        }));
        monaco.editor.setModelMarkers(model, 'typedbsl', monacoMarkers);
    },

    onDidChangeContent: function (containerId, dotNetRef) {
        const editor = this._editors[containerId];
        if (!editor) return;

        let debounceTimer = null;
        editor.onDidChangeModelContent(() => {
            if (debounceTimer) clearTimeout(debounceTimer);
            debounceTimer = setTimeout(() => {
                dotNetRef.invokeMethodAsync('OnEditorChanged', editor.getValue());
            }, 300);
        });
    },

    gotoPosition: function (containerId, line, column) {
        const editor = this._editors[containerId];
        if (!editor) return;
        editor.revealLineInCenter(line);
        editor.setPosition({ lineNumber: line, column: column });
        editor.focus();
    },

    dispose: function (containerId) {
        const editor = this._editors[containerId];
        if (editor) {
            editor.dispose();
            delete this._editors[containerId];
        }
    },

    downloadFile: function (filename, text) {
        const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = filename;
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
        URL.revokeObjectURL(url);
    },

    copyToClipboard: async function (text) {
        try {
            await navigator.clipboard.writeText(text);
        } catch {
            const ta = document.createElement('textarea');
            ta.value = text;
            ta.style.position = 'fixed';
            ta.style.opacity = '0';
            document.body.appendChild(ta);
            ta.select();
            document.execCommand('copy');
            document.body.removeChild(ta);
        }
    },
};