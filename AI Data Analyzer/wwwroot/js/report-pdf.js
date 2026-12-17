// Builds the dataset report as a PDF in the browser, so no data leaves the page.
// Text stays selectable. Libraries are downloaded only when a PDF is first requested.
window.reportPdf = (function () {
    'use strict';

    // The browser refuses a file that doesn't match its fingerprint.
    const LIBRARIES = [
        ['https://cdn.jsdelivr.net/npm/jspdf@4.2.1/dist/jspdf.umd.min.js',
            'sha384-qovJwSBbRDPP5cEjCp8S0UP66wrvnjaa60XMOGzTNanrThcrGfXfnZkvgY8N1KT3'],
        ['https://cdn.jsdelivr.net/npm/jspdf-autotable@5.0.9/dist/jspdf.plugin.autotable.min.js',
            'sha384-A77YsHWitrPuAj8E0AuB033EXzymUxIajnWKPzrrzqFoYYSCEpFennDUjMG2R1L3']
    ];
    const MARGIN = 15; // mm
    const PT = 0.3528; // one point in mm

    // The built-in PDF fonts cover Western European characters only (Windows-1252).
    const EXTRA = '€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ';
    const REPLACE = { '→': '->', '←': '<-', '≥': '>=', '≤': '<=', '≠': '!=', '≈': '~', '−': '-', '✓': 'Yes', '✗': 'No' };

    const isSupported = ch => {
        const code = ch.codePointAt(0);
        return (code >= 0x20 && code <= 0x7e) || (code >= 0xa0 && code <= 0xff) || EXTRA.includes(ch);
    };

    // Swaps common symbols for plain ones and drops emoji, which AI text often contains.
    function clean(text) {
        return Array.from(String(text).normalize('NFC').replace(/\s+/g, ' '))
            .map(ch => REPLACE[ch] ?? ch)
            .filter(ch => isSupported(ch) || !/[\p{Extended_Pictographic}\p{Emoji_Modifier}​-‍️]/u.test(ch))
            .join('')
            .trim();
    }

    const canWrite = text => Array.from(clean(text)).every(isSupported);

    let loading = null;
    function loadLibraries() {
        loading ??= LIBRARIES.reduce((previous, [src, integrity]) => previous.then(() => new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = src;
            script.integrity = integrity;
            script.crossOrigin = 'anonymous';
            script.onload = resolve;
            script.onerror = () => reject(new Error('Could not load ' + src));
            document.head.appendChild(script);
        })), Promise.resolve()).catch(error => {
            loading = null; // allow another try
            throw error;
        });
        return loading;
    }

    const tableRows = table => Array.from(table.rows, row => Array.from(row.cells, cell => clean(cell.textContent)));

    /**
     * report: { fileName, rowCount, columnCount, totalMissing, numericColumns, textColumns, dateColumns, missingPerColumn }
     * parts:  { tables: [HTMLTableElement], chart: HTMLCanvasElement | null, insights: HTMLElement | null }
     */
    async function download(report, parts) {
        await loadLibraries();

        const doc = new window.jspdf.jsPDF({ unit: 'mm', format: 'a4' });
        const pageWidth = doc.internal.pageSize.getWidth();
        const pageHeight = doc.internal.pageSize.getHeight();
        const width = pageWidth - 2 * MARGIN;
        const bottom = pageHeight - MARGIN - 5; // leaves room for the footer
        let y = MARGIN;

        const makeRoom = height => {
            if (y + height > bottom) { doc.addPage(); y = MARGIN; }
        };

        function write(text, { size = 10, style = 'normal', color = 34, indent = 0, marker = '', after = 2 } = {}) {
            const setFont = () => { doc.setFont('helvetica', style); doc.setFontSize(size); doc.setTextColor(color); };
            setFont();
            const lineHeight = size * PT * 1.35;
            doc.splitTextToSize(clean(text), width - indent).forEach((line, i) => {
                makeRoom(lineHeight);
                setFont();
                if (i === 0 && marker) doc.text(marker, MARGIN + indent - 2, y + size * PT, { align: 'right' });
                doc.text(line, MARGIN + indent, y + size * PT);
                y += lineHeight;
            });
            y += after;
        }

        function heading(text, keepWith = 20) {
            y += 4;
            makeRoom(8 + keepWith); // never leave a heading alone at the bottom of a page
            write(text, { size: 13, style: 'bold', after: 1 });
            doc.setDrawColor(221);
            doc.line(MARGIN, y, MARGIN + width, y);
            y += 3;
        }

        function table(rows, rightAligned = []) {
            if (rows.length === 0) return;
            doc.autoTable({
                head: [rows[0]],
                body: rows.slice(1),
                startY: y,
                margin: { left: MARGIN, right: MARGIN, top: MARGIN, bottom: pageHeight - bottom },
                theme: 'grid',
                styles: { font: 'helvetica', fontSize: 9, cellPadding: 1.6, textColor: 34, lineColor: 221, lineWidth: 0.1, overflow: 'linebreak' },
                headStyles: { fillColor: 245, textColor: 34, fontStyle: 'bold' },
                rowPageBreak: 'avoid',
                didParseCell: cell => { if (rightAligned.includes(cell.column.index)) cell.cell.styles.halign = 'right'; }
            });
            y = doc.lastAutoTable.finalY + 4;
        }

        // Walks the rendered insights: headings, paragraphs, lists and tables.
        function insights(node, depth = 0) {
            let loose = '';
            const flush = () => { if (clean(loose)) write(loose, { indent: depth * 6 }); loose = ''; };

            for (const child of node.childNodes) {
                const tag = child.nodeName;
                if (/^H[1-6]$/.test(tag)) {
                    flush();
                    y += 1;
                    makeRoom(14);
                    write(child.textContent, { size: 11, style: 'bold', after: 1 });
                } else if (tag === 'UL' || tag === 'OL') {
                    flush();
                    const items = Array.from(child.children);
                    items.forEach((item, i) => {
                        const own = item.cloneNode(true);
                        own.querySelectorAll('ul, ol').forEach(list => list.remove());
                        write(own.textContent, {
                            indent: (depth + 1) * 6, after: 0.8,
                            marker: tag === 'OL' ? (child.start + i) + '.' : '•'
                        });
                        item.querySelectorAll(':scope > ul, :scope > ol').forEach(list => {
                            const wrapper = document.createElement('div');
                            wrapper.appendChild(list.cloneNode(true));
                            insights(wrapper, depth + 1);
                        });
                    });
                    y += 1.5;
                } else if (tag === 'TABLE') {
                    flush();
                    table(tableRows(child));
                } else if (/^(P|PRE)$/.test(tag)) {
                    flush();
                    write(child.textContent, { indent: depth * 6 });
                } else if (/^(DIV|BLOCKQUOTE)$/.test(tag)) {
                    flush();
                    insights(child, depth);
                } else {
                    loose += child.textContent;
                }
            }
            flush();
        }

        write('Dataset Report', { size: 18, style: 'bold', after: 1 });
        write(report.fileName + ' · generated ' + new Date().toLocaleString(), { size: 9, color: 100 });

        heading('Overview');
        write(report.rowCount + ' rows, ' + report.columnCount + ' columns, ' + report.totalMissing + (report.totalMissing === 1 ? ' missing value' : ' missing values'));
        write('Numeric columns: ' + (report.numericColumns.join(', ') || '—'));
        write('Text columns: ' + (report.textColumns.join(', ') || '—'));
        if (report.dateColumns.length > 0) write('Date columns: ' + report.dateColumns.join(', '));

        if (parts.tables.length > 0) {
            heading('Statistics');
            parts.tables.forEach(t => {
                const right = Array.from(t.rows[0].cells).flatMap((c, i) => c.classList.contains('text-end') ? [i] : []);
                table(tableRows(t), right);
            });
        }

        heading('Missing values per column');
        table([['Column', 'Missing'], ...Object.entries(report.missingPerColumn).map(([name, n]) => [clean(name), String(n)])], [1]);

        if (parts.chart && parts.chart.width > 0) {
            let w = width;
            let h = w * parts.chart.height / parts.chart.width;
            const tallest = bottom - MARGIN - 20;
            if (h > tallest) { w *= tallest / h; h = tallest; }
            heading('Chart', h);
            doc.addImage(parts.chart.toDataURL('image/png'), 'PNG', MARGIN, y, w, h, undefined, 'FAST');
            y += h + 2;
        }

        heading('AI Insights');
        if (parts.insights) insights(parts.insights);
        else write('No AI insights were generated for this dataset.', { color: 100 });

        const pages = doc.getNumberOfPages();
        for (let page = 1; page <= pages; page++) {
            doc.setPage(page);
            doc.setFont('helvetica', 'normal');
            doc.setFontSize(8);
            doc.setTextColor(100);
            doc.text('Page ' + page + ' of ' + pages, pageWidth - MARGIN, pageHeight - 10, { align: 'right' });
        }

        doc.setProperties({ title: 'Dataset Report: ' + clean(report.fileName) });
        doc.save(report.fileName.replace(/\.[^.]+$/, '') + '-report.pdf');
    }

    return { download, canWrite };
})();
