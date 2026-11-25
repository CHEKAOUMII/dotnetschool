"""Read-only structural and raster inspection of synthetic production PDFs."""
from pathlib import Path
import json
import sys
import pypdfium2 as pdfium
from pypdf import PdfReader
from PIL import Image, ImageDraw

root = Path(sys.argv[1]) if len(sys.argv) > 1 else Path(__file__).parent / 'bin/Debug/net10.0-windows/output'
assert any(root.glob('*.pdf')), f'No synthetic PDFs found under {root}'
evidence = []
for path in sorted(root.glob('*.pdf')):
    reader = PdfReader(path)
    sizes = {(round(float(p.mediabox.width)), round(float(p.mediabox.height))) for p in reader.pages}
    expected = (595, 842) if path.stem.startswith(('students', 'seal-')) else (842, 595)
    if path.stem == 'reviewed-copy':
        assert sizes in ({(595, 842)}, {(842, 595)}), sizes
    else:
        assert sizes == {expected}, (path.stem, sizes)
    if path.stem == 'students2000':
        text = '\n'.join(p.extract_text() for p in reader.pages)
        assert all(f'D13{i:07}' in text for i in range(1, 2001))
    if path.stem.startswith('seal-'):
        image_count = sum(len(page.images) for page in reader.pages)
        assert image_count == (1 if path.stem == 'seal-on' else 0), (path.stem, image_count)
        assert '2024/2025' in ''.join(page.extract_text() for page in reader.pages)
    document = pdfium.PdfDocument(path)
    selected = sorted({0, len(document) // 2, len(document) - 1})
    if path.stem in ('teachers2000', 'Redistribution'):
        selected = sorted(set(selected + list(range(min(4, len(document))))))
    thumbnails = []
    for index in selected:
        page = document[index]
        bitmap = page.render(scale=1.25)
        rendered = bitmap.to_pil().convert('RGB')
        image = Image.new('RGB', (rendered.width, rendered.height + 30), 'white')
        image.paste(rendered, (0, 30))
        ImageDraw.Draw(image).text((10, 8), f'{path.stem} - page {index+1}/{len(document)}', fill='black')
        thumbnails.append(image)
        bitmap.close()
        page.close()
    width = max(i.width for i in thumbnails)
    height = max(i.height for i in thumbnails)
    columns = min(2, len(thumbnails))
    sheet = Image.new('RGB', (width * columns, height * ((len(thumbnails)+columns-1)//columns)), '#ddd')
    for index, image in enumerate(thumbnails):
        sheet.paste(image, ((index % columns)*width, (index // columns)*height))
    sheet.save(root / (path.stem + '-inspection.png'))
    evidence.append(dict(case=path.stem, pages=len(reader.pages), sizes=list(sizes), inspectedPages=[i+1 for i in selected]))
    document.close()
print(json.dumps(evidence, indent=2))
(root / 'pdf-structure.json').write_text(json.dumps(evidence, indent=2))
