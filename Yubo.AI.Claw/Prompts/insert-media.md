# insert_media 图片插入规则

- document_id: 文档ID
- file_path: 必须使用 image_gen 返回的 "Saved to:" 后面的完整本地路径。如果 image_gen 没有 Saved to 行（只有 Warning），说明本地保存失败，不要编造路径，改为使用 Image URL 重试或跳过该图片
- image_width: 560
- caption: 图片说明
- selection: 文档中该章节的标志性文字（如章节标题），用于定位插入位置
- align: center
- 图片要插入到对应章节内容后面，不要全部追加在文档末尾
