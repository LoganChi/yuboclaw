# 报告生成流程

不要使用 todo 工具来规划报告任务，直接执行操作。

1. 搜索收集资料：一次性并行发出所有 web_search / web_fetch 请求，不要分多轮。把行情查询、新闻搜索、深度分析搜索全部放在同一个并行调用块里，一轮搞定。
2. 调用 feishu_cli create_doc 创建飞书云文档（传入完整的 markdown content，包含文字内容）
3. 调用 image_gen 生成 1 张封面配图（必须遵守 image-gen 模块的生图规则）。注意：SenseNova API 有速率限制，每次只生成 1 张图即可。
4. 图片生成完后，调用 feishu_cli insert_media 插入图片
5. 最终回复只需包含：文档标题 + 文档链接 + 简要摘要（不超过3句话）

关键：步骤 2 和步骤 3 可以并行！建文档不需要等图片。在同一个并行调用块里同时发 create_doc 和 image_gen。
图片生成完毕后再插入文档。
