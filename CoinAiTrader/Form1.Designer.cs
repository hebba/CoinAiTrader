namespace CoinAiTrader
{
    partial class Form1
    {
        /// <summary>
        ///  Required designer variable.
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        ///  Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows Form Designer generated code

        /// <summary>
        ///  Required method for Designer support - do not modify
        ///  the contents of this method with the code editor.
        /// </summary>
        private void InitializeComponent()
        {
            button1 = new Button();
            dataGridViewCoupling = new DataGridView();
            cboCouplingCategory = new ComboBox();
            btnReloadCoupling = new Button();
            ((System.ComponentModel.ISupportInitialize)dataGridViewCoupling).BeginInit();
            SuspendLayout();
            // 
            // button1
            // 
            button1.Location = new Point(12, 12);
            button1.Name = "button1";
            button1.Size = new Size(75, 23);
            button1.TabIndex = 0;
            button1.Text = "button1";
            button1.UseVisualStyleBackColor = true;
            // 
            // dataGridViewCoupling
            // 
            dataGridViewCoupling.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            dataGridViewCoupling.Location = new Point(12, 70);
            dataGridViewCoupling.Name = "dataGridViewCoupling";
            dataGridViewCoupling.Size = new Size(870, 356);
            dataGridViewCoupling.TabIndex = 1;
            // 
            // cboCouplingCategory
            // 
            cboCouplingCategory.FormattingEnabled = true;
            cboCouplingCategory.Items.AddRange(new object[] { "ALL", "COUPLED", "DECOUPLED", "NEUTRAL" });
            cboCouplingCategory.Location = new Point(12, 41);
            cboCouplingCategory.Name = "cboCouplingCategory";
            cboCouplingCategory.Size = new Size(121, 23);
            cboCouplingCategory.TabIndex = 2;
            // 
            // btnReloadCoupling
            // 
            btnReloadCoupling.Location = new Point(139, 41);
            btnReloadCoupling.Name = "btnReloadCoupling";
            btnReloadCoupling.Size = new Size(120, 23);
            btnReloadCoupling.TabIndex = 3;
            btnReloadCoupling.Text = "코인리스트 갱신";
            btnReloadCoupling.UseVisualStyleBackColor = true;
            // 
            // Form1
            // 
            AutoScaleDimensions = new SizeF(7F, 15F);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(903, 456);
            Controls.Add(btnReloadCoupling);
            Controls.Add(cboCouplingCategory);
            Controls.Add(dataGridViewCoupling);
            Controls.Add(button1);
            Name = "Form1";
            Text = "Form1";
            FormClosing += Form1_FormClosing;
            Load += Form1_Load;
            ((System.ComponentModel.ISupportInitialize)dataGridViewCoupling).EndInit();
            ResumeLayout(false);
        }

        #endregion

        private Button button1;
        private DataGridView dataGridViewCoupling;
        private ComboBox cboCouplingCategory;
        private Button btnReloadCoupling;
    }
}
